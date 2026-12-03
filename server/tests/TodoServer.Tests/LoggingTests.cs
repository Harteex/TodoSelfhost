using System.Net;
using static TodoServer.Tests.AppFlow;

namespace TodoServer.Tests;

public sealed class LoggingTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"todoserver-logs-{Guid.NewGuid():N}");
    private readonly TestServer _server;

    public LoggingTests() =>
        _server = new TestServer(new Dictionary<string, string> { ["Todo:LogDirectory"] = _dir });

    public async ValueTask InitializeAsync() => await _server.CreateUserAsync();

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Log()
    {
        var file = Assert.Single(Directory.GetFiles(_dir, "todo-*.log"));
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(s).ReadToEnd();
    }

    [Fact]
    public async Task Requests_are_logged_without_codes_tokens_or_passwords()
    {
        var phone = await Device.SignInAsync(_server, "aaaaaaaaaaaaaaaa");
        await phone.SyncFoldersAsync();
        await phone.SendAsync(HttpMethod.Get, "tasks/x/attachments"); // unhandled -> warning

        var log = Log();
        Assert.Matches(@"\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} INFO  TodoServer\.Requests: GET /todob2/api/v1/taskfolders\?\S* -> 200 \d+ ms user=[0-9A-F]{16} app=aaaaaaaaaaaaaaaa", log);
        Assert.Contains("POST /auth/oauth20_token.srf -> 200", log);
        Assert.Contains("WARN  TodoServer.Sync: Unhandled sync call GET /todob2/api/v1/tasks/x/attachments", log);

        // secrets never end up in the log
        Assert.DoesNotContain("code=", log);
        Assert.DoesNotContain(TestServer.Password, log);
        var token = phone.Client.DefaultRequestHeaders.Authorization!.Parameter!;
        Assert.DoesNotContain(token, log);
    }

    [Fact]
    public async Task Sharing_invitation_tokens_are_not_logged()
    {
        var phone = await Device.SignInAsync(_server, "aaaaaaaaaaaaaaaa");
        var list = await phone.PostAsync("taskfolders", new { Name = "Shared" });
        var shared = await phone.OkAsync(HttpMethod.Post, "invitations", new { TaskFolderId = list["Id"]!.GetValue<string>() });
        var token = shared["SharingLink"]!.GetValue<string>().Split("InvitationToken=")[1];
        await phone.SendAsync(HttpMethod.Get, $"invitations/{token}");
        await phone.SendAsync(HttpMethod.Post, "invitations/accept", new { InvitationToken = token });
        await _server.Client("https://todo.test").GetAsync($"/sharing?InvitationToken={token}", TestContext.Current.CancellationToken);

        var log = Log();
        Assert.Contains("GET /todob2/api/v1/invitations/<token> -> 200", log);
        Assert.Contains("POST /todob2/api/v1/invitations/accept -> 201", log);
        Assert.Contains("GET /sharing -> 200", log);
        Assert.DoesNotContain(token, log);
    }

    [Fact]
    public async Task Auth_redirect_query_is_not_logged()
    {
        var c = _server.Client("https://todo.test");
        var res = await SubmitLogin(c, TestServer.Username, TestServer.Password);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        await c.GetAsync(new Uri(res.Headers.Location!.ToString()).PathAndQuery, TestContext.Current.CancellationToken);

        var log = Log();
        Assert.Contains("GET /auth/oauth20_desktop.srf -> 200", log);
        Assert.DoesNotContain("code=", log);
        Assert.DoesNotContain("state=", log);
    }
}
