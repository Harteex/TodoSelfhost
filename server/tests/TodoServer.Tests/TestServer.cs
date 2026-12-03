using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TodoServer.Auth;

namespace TodoServer.Tests;

/// <summary>Settable clock for expiry tests.</summary>
public sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>In-process server with its own SQLite file per test class instance.</summary>
public sealed class TestServer(IReadOnlyDictionary<string, string>? settings = null) : WebApplicationFactory<Program>
{
    public const string RedirectUri = "https://todo.test/auth/oauth20_desktop.srf";
    public const string ClientId = "000000004C18365E";
    public const string Username = "alice@example.com";
    public const string Password = "correct horse battery";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"todoserver-test-{Guid.NewGuid():N}.db");

    public TestClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={_dbPath};Pooling=False");
        builder.UseSetting("Todo:RedirectUri", RedirectUri);
        builder.UseSetting("Todo:AuthRequestsPerMinute", "1000");
        builder.UseSetting("Todo:LogDirectory", ""); // no log files from tests unless a test asks for them
        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
            builder.UseSetting(key, value);
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Clock);
        });
    }

    public async Task<Data.User> CreateUserAsync(string username = Username, string password = Password,
        string givenName = "Alice", string lastName = "Andersson")
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserService>()
            .CreateAsync(username, password, givenName, lastName);
    }

    public HttpClient Client(string baseAddress = "http://localhost") => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri(baseAddress),
    });

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { File.Delete(_dbPath); } catch (IOException) { }
    }
}

/// <summary>Performs the requests the app makes (MsaSignInActivity / MsaRefreshTokenApi).</summary>
public static class AppFlow
{
    public static string AuthorizeUrl(string username = "") =>
        "/auth/oauth20_authorize.srf?lw=1&client_id=" + TestServer.ClientId +
        "&scope=https://substrate.office.com/todo-internal.readwrite offline_access&response_type=code" +
        "&redirect_uri=" + TestServer.RedirectUri + "&state=ProjectCheshire&display=touch&noauthcancel=1&uaid=abc" +
        "&username=" + Uri.EscapeDataString(username);

    public static Task<HttpResponseMessage> SubmitLogin(HttpClient c, string username, string password,
        string clientId = TestServer.ClientId, string redirectUri = TestServer.RedirectUri) =>
        c.PostAsync("/auth/oauth20_authorize.srf", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["state"] = "ProjectCheshire",
            ["response_type"] = "code",
            ["username"] = username,
            ["password"] = password,
        }));

    /// <summary>Exactly what MsaSignInActivity.b1() does with the redirect URL.</summary>
    public static string ExtractCodeLikeApp(string url)
    {
        Assert.StartsWith(TestServer.RedirectUri, url.ToLowerInvariant());
        int start = url.IndexOf('=', url.IndexOf("code", StringComparison.Ordinal)) + 1;
        return Uri.UnescapeDataString(url[start..url.IndexOf('&', start)]);
    }

    public static async Task<string> LoginAndGetCode(HttpClient c, string username = TestServer.Username,
        string password = TestServer.Password)
    {
        var res = await SubmitLogin(c, username, password);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return ExtractCodeLikeApp(res.Headers.Location!.ToString());
    }

    public static Task<HttpResponseMessage> RedeemCode(HttpClient c, string code,
        string redirectUri = TestServer.RedirectUri) =>
        c.PostAsync("/auth/oauth20_token.srf", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = TestServer.ClientId,
            ["client_secret"] = "jnHdzbxXzkKuiFMlNE-We3mEyUwWkT8e",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code",
            ["uaid"] = "abc",
        }));

    public static Task<HttpResponseMessage> Refresh(HttpClient c, string refreshToken) =>
        c.PostAsync("/auth/oauth20_token.srf", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = TestServer.ClientId,
            ["client_secret"] = "jnHdzbxXzkKuiFMlNE-We3mEyUwWkT8e",
            ["scope"] = "https://substrate.office.com/todo-internal.readwrite",
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
            ["uaid"] = "abc",
        }));

    public static async Task<JsonElement> Json(HttpResponseMessage res) =>
        JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;

    public static Task<HttpResponseMessage> GetWithToken(HttpClient c, string url, string accessToken)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new("Bearer", accessToken);
        return c.SendAsync(req);
    }
}
