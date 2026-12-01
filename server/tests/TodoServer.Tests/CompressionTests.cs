using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using static TodoServer.Tests.AppFlow;

namespace TodoServer.Tests;

public sealed class CompressionTests : IAsyncLifetime
{
    private readonly TestServer _server = new();
    private Device _phone = null!;

    public async ValueTask InitializeAsync()
    {
        await _server.CreateUserAsync();
        _phone = await Device.SignInAsync(_server, "aaaaaaaaaaaaaaaa");
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private async Task<HttpResponseMessage> GetGzip(string url, HttpCompletionOption option = HttpCompletionOption.ResponseContentRead)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        return await _phone.Client.SendAsync(req, option, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Sync_json_is_gzipped_when_asked()
    {
        var res = await GetGzip(Device.Api + "taskfolders");
        Assert.Equal("gzip", Assert.Single(res.Content.Headers.ContentEncoding));
        await using var gz = new GZipStream(await res.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken), CompressionMode.Decompress);
        var json = await JsonNode.ParseAsync(gz, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("Tasks", json!["Value"]![0]!["Name"]!.GetValue<string>());

        // without Accept-Encoding: plain
        var plain = await _phone.Client.GetAsync(Device.Api + "taskfolders", TestContext.Current.CancellationToken);
        Assert.Empty(plain.Content.Headers.ContentEncoding);
    }

    [Fact]
    public async Task Realtime_stream_and_token_endpoint_are_not_compressed()
    {
        using var rt = await GetGzip(Device.Api + "realtime", HttpCompletionOption.ResponseHeadersRead);
        Assert.Empty(rt.Content.Headers.ContentEncoding);

        var c = _server.Client("https://todo.test");
        c.DefaultRequestHeaders.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        var code = await LoginAndGetCode(c);
        var token = await RedeemCode(c, code);
        Assert.Empty(token.Content.Headers.ContentEncoding);
    }
}
