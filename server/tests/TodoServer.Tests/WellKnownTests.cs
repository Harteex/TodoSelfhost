using System.Net;
using System.Text.Json.Nodes;

namespace TodoServer.Tests;

public sealed class WellKnownTests : IAsyncDisposable
{
    private readonly TestServer _server = new();

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Well_known_identifies_the_server_without_sign_in()
    {
        var res = await _server.Client().GetAsync("/.well-known/todo-server", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = JsonNode.Parse(await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal("todo-selfhost", json["server"]!.GetValue<string>());
        Assert.Equal(1, json["version"]!.GetValue<int>());
    }
}
