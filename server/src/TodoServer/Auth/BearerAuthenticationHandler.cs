using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace TodoServer.Auth;

/// <summary>Authenticates "Authorization: Bearer &lt;access token&gt;" against the token table.</summary>
public sealed class BearerAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    TokenService tokens)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Bearer";
    public const string UserPkClaim = "todo:user_pk";
    public const string UserIdClaim = "todo:user_id";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (string.IsNullOrEmpty(header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        var token = header["Bearer ".Length..].Trim();
        if (token.Length == 0)
            return AuthenticateResult.Fail("Empty bearer token");

        var user = await tokens.ValidateAccessTokenAsync(token);
        if (user is null)
            return AuthenticateResult.Fail("Invalid or expired token");

        var identity = new ClaimsIdentity(
        [
            new Claim(UserPkClaim, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(UserIdClaim, user.UserId),
            new Claim(ClaimTypes.Name, user.Username),
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}

public static class ClaimsPrincipalExtensions
{
    public static int UserPk(this ClaimsPrincipal p) =>
        int.Parse(p.FindFirstValue(BearerAuthenticationHandler.UserPkClaim)!, System.Globalization.CultureInfo.InvariantCulture);
}
