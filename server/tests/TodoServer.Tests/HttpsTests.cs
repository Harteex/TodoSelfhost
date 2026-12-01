using System.Net;

namespace TodoServer.Tests;

public sealed class HttpsTests : IAsyncDisposable
{
    private readonly TestServer _server = new(new Dictionary<string, string> { ["Todo:RequireHttps"] = "true" });

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Http_get_is_redirected_to_https()
    {
        var res = await _server.Client().GetAsync(AppFlow.AuthorizeUrl());
        Assert.Equal(HttpStatusCode.MovedPermanently, res.StatusCode);
        Assert.StartsWith("https://localhost/auth/oauth20_authorize.srf?", res.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Http_post_is_rejected()
    {
        var res = await AppFlow.SubmitLogin(_server.Client(), TestServer.Username, TestServer.Password);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Https_works_and_sends_hsts()
    {
        var res = await _server.Client("https://localhost").GetAsync(AppFlow.AuthorizeUrl());
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("max-age=", res.Headers.GetValues("Strict-Transport-Security").Single());
    }
}
