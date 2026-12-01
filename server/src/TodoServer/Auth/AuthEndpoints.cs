using Microsoft.Extensions.Options;

namespace TodoServer.Auth;

/// <summary>
/// Mimics the login.live.com OAuth2 endpoints used by the app's legacy WebView sign-in
/// (MsaSignInActivity + MsaRefreshTokenApi). See docs/protocol.md §4.
/// </summary>
public static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/auth");
        g.MapGet("/oauth20_authorize.srf", AuthorizeForm);
        g.MapPost("/oauth20_authorize.srf", Login).RequireRateLimiting(RateLimitPolicy).DisableAntiforgery();
        // The WebView detects this URL in onPageFinished, so it must load (200), not just redirect.
        g.MapGet("/oauth20_desktop.srf", (HttpContext ctx) => Html(ctx, LoginPage.Redirecting));
        g.MapPost("/oauth20_token.srf", Token).RequireRateLimiting(RateLimitPolicy).DisableAntiforgery();
    }

    private static IResult AuthorizeForm(HttpContext ctx, IOptions<ServerOptions> options)
    {
        var q = ctx.Request.Query;
        var error = CheckClient(options.Value, q["client_id"], q["redirect_uri"], q["response_type"]);
        if (error is not null)
            return Html(ctx, LoginPage.ErrorPage(error), StatusCodes.Status400BadRequest);

        return Html(ctx, LoginPage.Render(new LoginPage.Model(
            q["client_id"].ToString(), q["redirect_uri"].ToString(), q["state"].ToString(),
            q["username"].ToString(), null)));
    }

    private static async Task<IResult> Login(HttpContext ctx, IOptions<ServerOptions> options,
        UserService users, TokenService tokens)
    {
        var opt = options.Value;
        var f = await ctx.Request.ReadFormAsync();
        var error = CheckClient(opt, f["client_id"], f["redirect_uri"], f["response_type"]);
        if (error is not null)
            return Html(ctx, LoginPage.ErrorPage(error), StatusCodes.Status400BadRequest);

        string username = f["username"].ToString(), password = f["password"].ToString(), state = f["state"].ToString();
        var result = await users.VerifyLoginAsync(username, password);
        if (result.Status != LoginStatus.Success)
        {
            var message = result.Status == LoginStatus.LockedOut
                ? "Too many failed attempts. Try again later."
                : "Wrong username or password.";
            return Html(ctx, LoginPage.Render(new LoginPage.Model(opt.ClientId, opt.RedirectUri, state, username, message)));
        }

        var code = await tokens.CreateCodeAsync(result.User!, opt.ClientId, opt.RedirectUri);
        // The app reads the code from indexOf("code") up to the next '&', so a parameter must follow.
        return Results.Redirect($"{opt.RedirectUri}?code={code}&state={Uri.EscapeDataString(state)}");
    }

    private static async Task<IResult> Token(HttpContext ctx, IOptions<ServerOptions> options, TokenService tokens)
    {
        var opt = options.Value;
        var f = await ctx.Request.ReadFormAsync();
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers.Pragma = "no-cache";

        if (f["client_id"] != opt.ClientId)
            return OAuthError("invalid_client", "Unknown client_id.");

        switch (f["grant_type"].ToString())
        {
            case "authorization_code":
            {
                var user = await tokens.RedeemCodeAsync(f["code"].ToString(), opt.ClientId, f["redirect_uri"].ToString());
                if (user is null)
                    return OAuthError("invalid_grant", "The code is invalid, expired or already used.");
                var (access, refresh) = await tokens.IssueTokensAsync(user);
                return TokenResponse(opt, access, refresh, user.UserId);
            }
            case "refresh_token":
            {
                var refreshed = await tokens.RefreshAsync(f["refresh_token"].ToString());
                if (refreshed is not { } r)
                    return OAuthError("invalid_grant", "The refresh token is invalid or expired.");
                // refresh_token omitted: the app keeps its current one when none is returned.
                return TokenResponse(opt, r.AccessToken, null, r.User.UserId);
            }
            default:
                return OAuthError("unsupported_grant_type", "Only authorization_code and refresh_token are supported.");
        }
    }

    private static string? CheckClient(ServerOptions opt, string? clientId, string? redirectUri, string? responseType)
    {
        if (clientId != opt.ClientId)
            return "Unknown client.";
        if (!string.Equals(redirectUri, opt.RedirectUri, StringComparison.OrdinalIgnoreCase))
            return "Invalid redirect_uri.";
        if (responseType != "code")
            return "Unsupported response_type.";
        return null;
    }

    private static IResult TokenResponse(ServerOptions opt, string access, string? refresh, string userId)
    {
        var body = new Dictionary<string, object>
        {
            ["token_type"] = "bearer",
            ["expires_in"] = (int)opt.AccessTokenLifetime.TotalSeconds,
            ["access_token"] = access,
            ["user_id"] = userId,
        };
        if (refresh is not null)
            body["refresh_token"] = refresh;
        return Results.Json(body);
    }

    private static IResult OAuthError(string error, string description) =>
        Results.Json(new Dictionary<string, string> { ["error"] = error, ["error_description"] = description },
            statusCode: StatusCodes.Status400BadRequest);

    private static IResult Html(HttpContext ctx, string html, int status = StatusCodes.Status200OK)
    {
        var h = ctx.Response.Headers;
        h.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
        h.XFrameOptions = "DENY";
        h.XContentTypeOptions = "nosniff";
        h["Referrer-Policy"] = "no-referrer";
        h.CacheControl = "no-store";
        return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
    }
}
