using System.Net;
using Microsoft.Extensions.DependencyInjection;
using static TodoServer.Tests.AppFlow;

namespace TodoServer.Tests;

public sealed class AuthFlowTests : IAsyncLifetime
{
    private readonly TestServer _server = new();
    private HttpClient _c = null!;

    public async ValueTask InitializeAsync()
    {
        _c = _server.Client();
        await _server.CreateUserAsync();
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Authorize_page_shows_form_with_prefilled_username()
    {
        var res = await _c.GetAsync(AuthorizeUrl(TestServer.Username));
        var html = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("<form method=\"post\"", html);
        Assert.Contains("value=\"alice@example.com\"", html);
        Assert.Contains("value=\"ProjectCheshire\"", html);
        Assert.Equal("DENY", res.Headers.GetValues("X-Frame-Options").Single());
    }

    [Theory]
    [InlineData("client_id=000000004C18365E", "client_id=wrong")]
    [InlineData("redirect_uri=https://todo.test/", "redirect_uri=https://evil.test/")]
    [InlineData("response_type=code", "response_type=token")]
    public async Task Authorize_rejects_bad_client_parameters(string from, string to)
    {
        var res = await _c.GetAsync(AuthorizeUrl().Replace(from, to));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Full_flow_code_token_profile_refresh()
    {
        var login = await SubmitLogin(_c, "Alice@Example.com ", TestServer.Password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        var location = login.Headers.Location!.ToString();
        Assert.EndsWith("&state=ProjectCheshire", location);
        var code = ExtractCodeLikeApp(location);

        var desktop = await _c.GetAsync(new Uri(location).PathAndQuery);
        Assert.Equal(HttpStatusCode.OK, desktop.StatusCode);

        var tokenRes = await RedeemCode(_c, code);
        Assert.Equal(HttpStatusCode.OK, tokenRes.StatusCode);
        var token = await Json(tokenRes);
        var access = token.GetProperty("access_token").GetString()!;
        var refresh = token.GetProperty("refresh_token").GetString()!;
        var userId = token.GetProperty("user_id").GetString()!;
        Assert.Matches("^[0-9A-F]{16}$", userId);
        Assert.Equal("no-store", tokenRes.Headers.CacheControl!.ToString());

        var profile = await Json(await GetWithToken(_c, "/profile/v1.0/me/profile", access));
        Assert.Equal("Alice", profile.GetProperty("names")[0].GetProperty("givenName").GetString());
        Assert.Equal("Andersson", profile.GetProperty("names")[0].GetProperty("lastName").GetString());
        Assert.Equal(TestServer.Username, profile.GetProperty("accounts")[0].GetProperty("passportMemberName").GetString());
        Assert.Equal(3, profile.GetProperty("accounts")[0].GetProperty("ageGroup").GetInt32());

        var graph = await Json(await GetWithToken(_c, "/v1.0/me", access));
        Assert.Equal(TestServer.Username, graph.GetProperty("userPrincipalName").GetString());
        Assert.Equal("Andersson", graph.GetProperty("surname").GetString());

        var refreshed = await Refresh(_c, refresh);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var r = await Json(refreshed);
        Assert.False(r.TryGetProperty("refresh_token", out _));
        Assert.Equal(userId, r.GetProperty("user_id").GetString());
        var access2 = r.GetProperty("access_token").GetString()!;
        Assert.NotEqual(access, access2);
        Assert.Equal(HttpStatusCode.OK, (await GetWithToken(_c, "/profile/v1.0/me/profile", access2)).StatusCode);
    }

    [Fact]
    public async Task Wrong_password_shows_error_without_code()
    {
        var res = await SubmitLogin(_c, TestServer.Username, "wrong password!");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("Wrong username or password.", await res.Content.ReadAsStringAsync());

        var unknown = await SubmitLogin(_c, "nobody@example.com", TestServer.Password);
        Assert.Contains("Wrong username or password.", await unknown.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Login_post_rejects_bad_redirect_uri()
    {
        var res = await SubmitLogin(_c, TestServer.Username, TestServer.Password, redirectUri: "https://evil.test/x");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Lockout_after_repeated_failures_then_expires()
    {
        for (int i = 0; i < 5; i++)
            await SubmitLogin(_c, TestServer.Username, "wrong password!");

        var locked = await SubmitLogin(_c, TestServer.Username, TestServer.Password);
        Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
        Assert.Contains("Too many failed attempts", await locked.Content.ReadAsStringAsync());

        _server.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Equal(HttpStatusCode.Redirect, (await SubmitLogin(_c, TestServer.Username, TestServer.Password)).StatusCode);
    }

    [Fact]
    public async Task Lockout_holds_against_parallel_guesses()
    {
        // A burst of parallel guesses must not get more password checks than MaxFailedLogins (5):
        // the others have to be refused as locked out.
        var responses = await Task.WhenAll(Enumerable.Range(0, 30)
            .Select(i => SubmitLogin(_server.Client(), TestServer.Username, $"wrong password {i}")));
        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));
        int checkedGuesses = bodies.Count(b => b.Contains("Wrong username or password"));
        Assert.True(checkedGuesses <= 5, $"{checkedGuesses} of 30 parallel guesses were checked against the password");
    }

    [Fact]
    public async Task Code_is_single_use()
    {
        var code = await LoginAndGetCode(_c);
        Assert.Equal(HttpStatusCode.OK, (await RedeemCode(_c, code)).StatusCode);

        var again = await RedeemCode(_c, code);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("invalid_grant", (await Json(again)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Code_expires()
    {
        var code = await LoginAndGetCode(_c);
        _server.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(HttpStatusCode.BadRequest, (await RedeemCode(_c, code)).StatusCode);
    }

    [Fact]
    public async Task Code_requires_same_redirect_uri()
    {
        var code = await LoginAndGetCode(_c);
        Assert.Equal(HttpStatusCode.BadRequest, (await RedeemCode(_c, code, "https://login.live.com/oauth20_desktop.srf")).StatusCode);
    }

    [Fact]
    public async Task Access_token_expires_but_refresh_still_works()
    {
        var token = await Json(await RedeemCode(_c, await LoginAndGetCode(_c)));
        var access = token.GetProperty("access_token").GetString()!;

        _server.Clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetWithToken(_c, "/profile/v1.0/me/profile", access)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Refresh(_c, token.GetProperty("refresh_token").GetString()!)).StatusCode);
    }

    [Fact]
    public async Task Refresh_token_idle_expiry()
    {
        var token = await Json(await RedeemCode(_c, await LoginAndGetCode(_c)));
        _server.Clock.Advance(TimeSpan.FromDays(181));
        var res = await Refresh(_c, token.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Revoke_signs_out_everything()
    {
        var token = await Json(await RedeemCode(_c, await LoginAndGetCode(_c)));
        using (var scope = _server.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<Auth.UserService>();
            var tokens = scope.ServiceProvider.GetRequiredService<Auth.TokenService>();
            await tokens.RevokeAllAsync((await users.FindAsync(TestServer.Username))!.Id);
        }

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await GetWithToken(_c, "/profile/v1.0/me/profile", token.GetProperty("access_token").GetString()!)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Refresh(_c, token.GetProperty("refresh_token").GetString()!)).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer not-a-token")]
    public async Task Profile_requires_valid_token(string? header)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/profile/v1.0/me/profile");
        if (header is not null)
            req.Headers.TryAddWithoutValidation("Authorization", header);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _c.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Token_endpoint_rejects_unknown_client_and_grant()
    {
        var badClient = await _c.PostAsync("/auth/oauth20_token.srf", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["client_id"] = "x", ["grant_type"] = "refresh_token" }));
        Assert.Equal("invalid_client", (await Json(badClient)).GetProperty("error").GetString());

        var badGrant = await _c.PostAsync("/auth/oauth20_token.srf", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["client_id"] = TestServer.ClientId, ["grant_type"] = "password" }));
        Assert.Equal("unsupported_grant_type", (await Json(badGrant)).GetProperty("error").GetString());
    }
}

public sealed class OptionsTests
{
    [Theory]
    [InlineData("https://todo.example.com/auth/oauth20_desktop.srf", true)]
    [InlineData("http://todo.example.com/auth/oauth20_desktop.srf", false)]
    [InlineData("https://Todo.example.com/auth/oauth20_desktop.srf", false)]
    [InlineData("https://vscode.example.com/auth/oauth20_desktop.srf", false)]
    [InlineData("https://todo.example.com/auth/oauth20_desktop.srf?x=1", false)]
    public void RedirectUri_validation(string uri, bool valid)
    {
        var opt = new ServerOptions { RedirectUri = uri };
        if (valid)
            opt.Validate();
        else
            Assert.Throws<InvalidOperationException>(opt.Validate);
    }
}
