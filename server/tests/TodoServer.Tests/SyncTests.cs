using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using static TodoServer.Tests.AppFlow;

namespace TodoServer.Tests;

/// <summary>An app instance: bearer token + its own X-Todo-Request-Id, remembering DeltaLinks like the app.</summary>
public sealed class Device(HttpClient c, string requestId)
{
    public const string Api = "/todob2/api/v1/";
    public string RequestId { get; } = requestId;
    public HttpClient Client { get; } = c;
    private readonly Dictionary<string, string> _deltaLinks = [];

    public static async Task<Device> SignInAsync(TestServer server, string requestId,
        string username = TestServer.Username, string password = TestServer.Password)
    {
        var c = server.Client("https://todo.test");
        var code = await LoginAndGetCode(c, username, password);
        var token = (await Json(await RedeemCode(c, code))).GetProperty("access_token").GetString()!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        c.DefaultRequestHeaders.Add("X-Todo-Request-Id", requestId);
        return new Device(c, requestId);
    }

    public async Task<(HttpStatusCode Status, JsonNode? Json)> SendAsync(HttpMethod method, string url, object? body = null)
    {
        var req = new HttpRequestMessage(method, url.StartsWith("http", StringComparison.Ordinal) ? url : Api + url);
        if (body is not null)
        {
            var json = body as string ?? System.Text.Json.JsonSerializer.Serialize(body);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        var res = await Client.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    public async Task<JsonObject> OkAsync(HttpMethod method, string url, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var (status, json) = await SendAsync(method, url, body);
        Assert.True(status == expected, $"{method} {url}: expected {expected}, got {status} {json?.ToJsonString()}");
        return json!.AsObject();
    }

    public Task<JsonObject> PostAsync(string url, object body) => OkAsync(HttpMethod.Post, url, body, HttpStatusCode.Created);
    public Task<JsonObject> PatchAsync(string url, object body) => OkAsync(HttpMethod.Patch, url, body);

    public async Task DeleteAsync(string url)
    {
        var (status, _) = await SendAsync(HttpMethod.Delete, url);
        Assert.Equal(HttpStatusCode.NoContent, status);
    }

    /// <summary>First call: full sync. Later calls: GET the stored DeltaLink verbatim.</summary>
    public async Task<JsonArray> SyncAsync(string collectionUrl)
    {
        var url = _deltaLinks.GetValueOrDefault(collectionUrl, collectionUrl);
        var res = await OkAsync(HttpMethod.Get, url);
        _deltaLinks[collectionUrl] = res["DeltaLink"]!.GetValue<string>();
        return res["Value"]!.AsArray();
    }

    public Task<JsonArray> SyncFoldersAsync() =>
        SyncAsync("taskfolders?$select=*,AllExtensions/Com_Wunderlist_Import,AllExtensions/Com_Microsoft_Grocery_Configs&maxPageSize=50");

    public Task<JsonArray> SyncTasksAsync(string folderId) =>
        SyncAsync($"tasks?$expand=LinkedEntities&parentFolderId={Uri.EscapeDataString(folderId)}&maxPageSize=50");

    public Task<JsonArray> SyncGroupsAsync() => SyncAsync("foldergroups?maxPageSize=50");
}

public sealed class SyncTests : IAsyncLifetime
{
    private readonly TestServer _server = new(new Dictionary<string, string> { ["Todo:RealtimeKeepAlive"] = "00:00:00.5" });
    private Device _a = null!; // phone A
    private Device _b = null!; // phone B, same account

    public async ValueTask InitializeAsync()
    {
        await _server.CreateUserAsync();
        _a = await Device.SignInAsync(_server, "aaaaaaaaaaaaaaaa");
        _b = await Device.SignInAsync(_server, "bbbbbbbbbbbbbbbb");
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private static string Id(JsonNode n) => n["Id"]!.GetValue<string>();
    private static string? S(JsonNode? n) => n?.GetValue<string>();

    private async Task<string> DefaultFolderIdAsync(Device d) =>
        Id((await d.SyncFoldersAsync()).Single(f => f!["IsDefaultFolder"]!.GetValue<bool>())!);

    private static object NewTask(string subject, string folderId) => new Dictionary<string, object?>
    {
        ["Status"] = "NotStarted", ["OrderDateTime"] = "2026-11-29T14:15:27.2060000Z", ["Recurrence"] = null,
        ["UncommittedDue"] = false, ["CommittedOrder"] = null, ["IsReminderOn"] = false, ["ReminderDateTime"] = null,
        ["CreatedWithLocalId"] = "LOCAL_ID_android:aaaaaaaaaaaaaaaa$:" + Guid.NewGuid().ToString("N"),
        ["DueDateTime"] = null, ["ParentFolderId"] = folderId, ["Subject"] = subject, ["CommittedDay"] = null,
        ["Importance"] = "Normal", ["CompletedDateTime"] = null, ["PostponedDay"] = null, ["BodyLastModifiedTime"] = null,
        ["Body"] = new { Content = (string?)null, ContentType = "HTML" }, ["IsIgnored"] = false,
    };

    [Fact]
    public async Task New_account_has_default_list_and_settings()
    {
        var folders = await _a.SyncFoldersAsync();
        var f = Assert.Single(folders)!;
        Assert.Equal("Tasks", S(f["Name"]));
        Assert.True(f["IsDefaultFolder"]!.GetValue<bool>());
        Assert.Equal("blue", S(f["ThemeColor"]));
        Assert.Empty(await _a.SyncGroupsAsync());

        var settings = await _a.OkAsync(HttpMethod.Get, "settings");
        Assert.Equal("PhysicalEnvironment", S(settings["Value"]![0]!["Key"]));

        var caps = await _a.OkAsync(HttpMethod.Get, "capabilities");
        Assert.Contains(caps["Value"]!.AsArray(), c => S(c!["Name"]) == "FolderGroups" && c["IsSupported"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Delta_link_is_absolute_and_reports_only_changes()
    {
        await _b.SyncFoldersAsync();
        var res = await _a.OkAsync(HttpMethod.Get, "taskfolders?maxPageSize=50");
        Assert.StartsWith("https://todo.test/todob2/api/v1/taskfolders?deltatoken=", S(res["DeltaLink"]));

        var created = await _a.PostAsync("taskfolders", new
        {
            SortType = 0, OrderDateTime = "2026-11-29T11:51:54.3110000Z", ShowCompletedTasks = true,
            ThemeBackground = "mountain", ThemeColor = "dark_purple", SortAscending = false,
            ParentFolderGroupId = (string?)null, Name = "My test list",
        });
        Assert.Equal("My test list", S(created["Name"]));
        Assert.False(created["IsDefaultFolder"]!.GetValue<bool>());
        Assert.Equal("Synced", S(created["SyncStatus"]));
        Assert.NotNull(created["AllExtensions"]!["Com_Microsoft_Grocery_Configs"]);

        var delta = await _b.SyncFoldersAsync();
        Assert.Equal(Id(created), Id(Assert.Single(delta)!));
        Assert.Empty(await _b.SyncFoldersAsync());

        var renamed = await _a.PatchAsync($"taskfolders/{Id(created)}?$select=*,AllExtensions/Com_Microsoft_Grocery_Configs",
            new { Name = "Renamed", AllExtensions = new { Com_Microsoft_Grocery_Configs = new { IsGrocery = true } } });
        Assert.Equal("Renamed", S(renamed["Name"]));
        Assert.NotEqual(S(created["ChangeKey"]), S(renamed["ChangeKey"]));
        Assert.True(renamed["AllExtensions"]!["Com_Microsoft_Grocery_Configs"]!["IsGrocery"]!.GetValue<bool>());
        Assert.Equal("DISABLED", S(renamed["AllExtensions"]!["Com_Microsoft_Grocery_Configs"]!["AutoSuggestSetting"]));
        Assert.Equal("Renamed", S(Assert.Single(await _b.SyncFoldersAsync())!["Name"]));
    }

    [Fact]
    public async Task Task_create_patch_and_delete_reach_the_other_device()
    {
        var folder = await DefaultFolderIdAsync(_a);
        await _b.SyncTasksAsync(folder);

        var request = NewTask("Hej", folder);
        var task = await _a.PostAsync($"taskfolders/{folder}/tasks", request);
        Assert.Equal(S(System.Text.Json.JsonSerializer.SerializeToNode(request)!["CreatedWithLocalId"]), S(task["CreatedWithLocalId"]));
        Assert.Equal("", S(task["Body"]!["Content"]));
        Assert.Equal(TestUserId(), S(task["CreatedByUser"]!["Id"]));
        Assert.Equal("aaaaaaaaaaaaaaaa", S(task["CreatedByRequestId"]));
        Assert.Empty(task["Subtasks"]!.AsArray());
        Assert.Equal(Id(task), Id(Assert.Single(await _b.SyncTasksAsync(folder))!));

        // Due date: date-only in the sender's zone -> UTC midnight + DueDate. My Day day -> T00:00:00Z.
        var patched = await _a.PatchAsync($"tasks/{Id(task)}", new
        {
            DueDateTime = new { DateTime = "2026-12-06", TimeZone = "Europe/Berlin" },
            CommittedDay = "2026-11-29", CommittedOrder = "2026-11-29T14:27:02.9910000Z", PostponedDay = (string?)null,
        });
        Assert.Equal("2026-12-06T00:00:00.0000000", S(patched["DueDateTime"]!["DateTime"]));
        Assert.Equal("UTC", S(patched["DueDateTime"]!["TimeZone"]));
        Assert.Equal("2026-12-06", S(patched["DueDate"]));
        Assert.Equal("2026-11-29T00:00:00Z", S(patched["CommittedDay"]));
        Assert.Equal("Hej", S(patched["Subject"]));

        var done = await _a.PatchAsync($"tasks/{Id(task)}", new
        {
            Status = "Completed", IsReminderOn = false, CompletedDateTime = new { DateTime = "2026-11-29", TimeZone = "UTC" },
        });
        Assert.Equal("Completed", S(done["Status"]));
        Assert.Equal("2026-11-29T00:00:00.0000000", S(done["CompletedDateTime"]!["DateTime"]));
        Assert.Equal(TestUserId(), S(done["CompletedByUser"]!["Id"]));

        var undone = await _a.PatchAsync($"tasks/{Id(task)}", new { Status = "NotStarted", IsReminderOn = false, CompletedDateTime = (string?)null });
        Assert.Null(undone["CompletedByUser"]);
        Assert.Null(undone["CompletedDateTime"]);

        Assert.Equal("NotStarted", S(Assert.Single(await _b.SyncTasksAsync(folder))!["Status"]));

        await _a.DeleteAsync($"tasks/{Id(task)}");
        var gone = Assert.Single(await _b.SyncTasksAsync(folder))!;
        Assert.Equal(Id(task), Id(gone));
        Assert.Equal("deleted", S(gone["Reason"]));

        var (status, err) = await _a.SendAsync(HttpMethod.Patch, $"tasks/{Id(task)}", new { Subject = "x" });
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("ErrorItemNotFound", S(err!["error"]!["code"]));
    }

    private string TestUserId()
    {
        using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(_server.Services);
        var db = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<TodoServer.Data.TodoDbContext>(scope.ServiceProvider);
        return db.Users.Single().UserId;
    }

    [Fact]
    public async Task Moving_a_task_keeps_its_id_and_removes_it_from_the_old_list()
    {
        var inbox = await DefaultFolderIdAsync(_a);
        var other = Id(await _a.PostAsync("taskfolders", new { Name = "Other" }));
        var task = await _a.PostAsync($"taskfolders/{inbox}/tasks", NewTask("Move me", inbox));
        await _b.SyncTasksAsync(inbox);
        await _b.SyncTasksAsync(other);

        var moved = await _a.PatchAsync($"tasks/{Id(task)}", new { OrderDateTime = "2026-11-29T15:00:00.0000000Z", ParentFolderId = other });
        Assert.Equal(Id(task), Id(moved));
        Assert.Equal(other, S(moved["ParentFolderId"]));

        Assert.Equal("deleted", S(Assert.Single(await _b.SyncTasksAsync(inbox))!["Reason"]));
        Assert.Equal(Id(task), Id(Assert.Single(await _b.SyncTasksAsync(other))!));

        // and back again: the old list must not report it deleted any more
        await _a.PatchAsync($"tasks/{Id(task)}", new { ParentFolderId = inbox });
        var back = Assert.Single(await _b.SyncTasksAsync(inbox))!;
        Assert.Null(back["Reason"]);
        Assert.Equal("Move me", S(back["Subject"]));

        var (status, err) = await _a.SendAsync(HttpMethod.Patch, $"tasks/{Id(task)}", new { ParentFolderId = "nope" });
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("FolderNotFound", S(err!["error"]!["code"]));
    }

    [Fact]
    public async Task Completing_a_recurring_task_advances_it_and_creates_a_completed_copy()
    {
        var folder = await DefaultFolderIdAsync(_a);
        var task = await _a.PostAsync($"taskfolders/{folder}/tasks", NewTask("lol", folder));
        await _a.PatchAsync($"tasks/{Id(task)}", new
        {
            Recurrence = new { FirstDayOfWeek = "Sunday", Interval = 1, IntervalType = (string?)null, RecurrenceType = "Weekly", WeekDays = new[] { "Sunday" } },
            UncommittedDue = false,
            DueDateTime = new { DateTime = "2026-11-29", TimeZone = "Europe/Berlin" },
            IsReminderOn = true,
            ReminderDateTime = new { DateTime = "2026-11-29T09:00:00.0000000Z", TimeZone = "UTC" },
        });
        var step = await _a.PostAsync($"tasks/{Id(task)}/subtasks", new { OrderDateTime = "2026-11-29T12:06:42.6570000Z", IsCompleted = false, Subject = "Step" });
        await _a.PatchAsync($"tasks/{Id(task)}/subtasks/{Id(step)}", new { IsCompleted = true });
        await _b.SyncTasksAsync(folder);

        var res = await _a.PatchAsync($"tasks/{Id(task)}", new
        {
            Status = "Completed", IsReminderOn = false, CompletedDateTime = new { DateTime = "2026-11-29", TimeZone = "UTC" },
        });

        // The task itself moves on to the next week.
        Assert.Equal(Id(task), Id(res));
        Assert.Equal("NotStarted", S(res["Status"]));
        Assert.Null(res["CompletedDateTime"]);
        Assert.Equal("2026-12-06T00:00:00.0000000", S(res["DueDateTime"]!["DateTime"]));
        Assert.Equal("2026-12-06", S(res["DueDate"]));
        Assert.True(res["Recurrence"]!["CompletingWillTriggerAnotherRecurrence"]!.GetValue<bool>());
        Assert.Equal(new[] { "Sunday" }, res["Recurrence"]!["WeekDays"]!.AsArray().Select(S));
        Assert.False(res["Subtasks"]![0]!["IsCompleted"]!.GetValue<bool>());
        Assert.True(res["IsReminderOn"]!.GetValue<bool>());
        Assert.Equal("2026-12-06T09:00:00.0000000Z", S(res["ReminderDateTime"]!["DateTime"]));

        // A completed copy appears in the delta, before the advanced task.
        var delta = await _b.SyncTasksAsync(folder);
        Assert.Equal(2, delta.Count);
        var copy = delta[0]!;
        Assert.NotEqual(Id(task), Id(copy));
        Assert.Equal("Completed", S(copy["Status"]));
        Assert.Equal("lol", S(copy["Subject"]));
        Assert.Equal("2026-11-29", S(copy["DueDate"]));
        Assert.Equal("2026-11-29T00:00:00.0000000", S(copy["CompletedDateTime"]!["DateTime"]));
        Assert.False(copy["Recurrence"]!["CompletingWillTriggerAnotherRecurrence"]!.GetValue<bool>());
        Assert.Equal("", S(copy["CreatedWithLocalId"]));
        Assert.True(copy["Subtasks"]![0]!["IsCompleted"]!.GetValue<bool>());
        Assert.NotEqual(Id(step), Id(copy["Subtasks"]![0]!));
        Assert.Equal(Id(task), Id(delta[1]!));

        // Completing the copy again (or editing it) doesn't spawn more copies.
        await _a.PatchAsync($"tasks/{Id(copy)}", new { Subject = "lol (done)" });
        Assert.Single(await _b.SyncTasksAsync(folder));
    }

    [Fact]
    public async Task Steps_are_embedded_in_the_task_and_bump_it_into_the_delta()
    {
        var folder = await DefaultFolderIdAsync(_a);
        var task = await _a.PostAsync($"taskfolders/{folder}/tasks", NewTask("With steps", folder));
        await _b.SyncTasksAsync(folder);

        var step = await _a.PostAsync($"tasks/{Id(task)}/subtasks", new { OrderDateTime = "2026-11-29T12:06:42.6570000Z", IsCompleted = false, Subject = "Steppy" });
        Assert.Null(step["CompletedDateTime"]);
        Assert.Null(step["ExternalId"]);
        Assert.True(Guid.TryParse(Id(step), out _));

        var done = await _a.PatchAsync($"tasks/{Id(task)}/subtasks/{Id(step)}", new { IsCompleted = true });
        Assert.NotNull(S(done["CompletedDateTime"]));
        Assert.Equal("Steppy", S(done["Subject"]));

        var synced = Assert.Single(await _b.SyncTasksAsync(folder))!;
        Assert.True(synced["Subtasks"]![0]!["IsCompleted"]!.GetValue<bool>());

        await _a.DeleteAsync($"tasks/{Id(task)}/subtasks/{Id(step)}");
        Assert.Empty(Assert.Single(await _b.SyncTasksAsync(folder))!["Subtasks"]!.AsArray());

        var (status, _) = await _a.SendAsync(HttpMethod.Delete, $"tasks/{Id(task)}/subtasks/{Id(step)}");
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Fact]
    public async Task Deleting_a_list_deletes_its_tasks()
    {
        var inbox = await DefaultFolderIdAsync(_a);
        var list = Id(await _a.PostAsync("taskfolders", new { Name = "Doomed" }));
        var task = await _a.PostAsync($"taskfolders/{list}/tasks", NewTask("Doomed task", list));
        await _b.SyncFoldersAsync();
        await _b.SyncTasksAsync(list);

        await _a.DeleteAsync($"taskfolders/{list}");
        var deleted = Assert.Single(await _b.SyncFoldersAsync())!;
        Assert.Equal(list, Id(deleted));
        Assert.Equal("deleted", S(deleted["Reason"]));

        var (status, err) = await _b.SendAsync(HttpMethod.Get, $"tasks?parentFolderId={Uri.EscapeDataString(list)}");
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("FolderNotFound", S(err!["error"]!["code"]));
        Assert.Equal(HttpStatusCode.NotFound, (await _a.SendAsync(HttpMethod.Get, $"tasks/{Id(task)}")).Status);

        (status, err) = await _a.SendAsync(HttpMethod.Delete, $"taskfolders/{inbox}");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("CantDeleteDefaultFolder", S(err!["error"]!["code"]));
    }

    [Fact]
    public async Task Groups_sync_and_deleting_one_ungroups_its_lists()
    {
        await _b.SyncGroupsAsync();
        var group = await _a.PostAsync("foldergroups", new { OrderDateTime = "2026-11-29T06:03:42.0000000Z", Name = "Group" });
        Assert.Equal("Group", S(group["Name"]));
        Assert.Equal("2026-11-29T06:03:42.0000000Z", S(group["OrderDateTime"]));
        var list = await _a.PostAsync("taskfolders", new { Name = "Grouped", ParentFolderGroupId = Id(group) });
        Assert.Equal(Id(group), Id(Assert.Single(await _b.SyncGroupsAsync())!));
        await _b.SyncFoldersAsync();

        Assert.Equal("Renamed", S((await _a.PatchAsync($"foldergroups/{Id(group)}", new { Name = "Renamed" }))["Name"]));
        await _a.DeleteAsync($"foldergroups/{Id(group)}");

        Assert.Equal("deleted", S(Assert.Single(await _b.SyncGroupsAsync())!["Reason"]));
        var ungrouped = Assert.Single(await _b.SyncFoldersAsync())!;
        Assert.Equal(Id(list), Id(ungrouped));
        Assert.Null(ungrouped["ParentFolderGroupId"]);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("999999")]
    public async Task Unknown_delta_token_asks_for_a_full_resync(string token)
    {
        var (status, err) = await _a.SendAsync(HttpMethod.Get, $"taskfolders?deltatoken={token}");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("SyncStateNotFound", S(err!["error"]!["code"]));
    }

    [Fact]
    public async Task Settings_are_stored_as_strings()
    {
        var res = await _a.OkAsync(HttpMethod.Patch, "settings/SoundOnCompletion", new { Value = "false" }, HttpStatusCode.Created);
        Assert.Equal("SoundOnCompletion", S(res["Key"]));
        Assert.Equal("false", S(res["Value"]));
        var all = (await _b.OkAsync(HttpMethod.Get, "settings"))["Value"]!.AsArray();
        Assert.Contains(all, s => S(s!["Key"]) == "SoundOnCompletion" && S(s["Value"]) == "false");
    }

    [Fact]
    public async Task Push_registration_is_accepted_and_unknown_calls_get_404()
    {
        var res = await _a.OkAsync(HttpMethod.Post, "PushNotifications/Devices", new
        {
            DeviceNotificationId = "fcm", DeviceLanguage = "en-US", PushToSync = true, DeviceId = "aaaaaaaaaaaaaaaa",
            PushNotificationPlatform = "GCM", PackageId = "com.microsoft.todos.android",
        });
        Assert.NotNull(S(res["SubscriptionId"]));
        Assert.Equal(HttpStatusCode.NotFound, (await _a.SendAsync(HttpMethod.Get, "tasks/x/attachments")).Status);
    }

    [Fact]
    public async Task Sync_api_requires_a_token_and_users_are_isolated()
    {
        var anonymous = _server.Client("https://todo.test");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Device.Api + "taskfolders")).StatusCode);

        await _server.CreateUserAsync("bob@example.com", "another long password");
        var bob = await Device.SignInAsync(_server, "cccccccccccccccc", "bob@example.com", "another long password");
        var aliceList = await _a.PostAsync("taskfolders", new { Name = "Alice's" });

        var bobFolders = await bob.SyncFoldersAsync();
        Assert.Equal("Tasks", S(Assert.Single(bobFolders)!["Name"]));
        Assert.Equal(HttpStatusCode.NotFound, (await bob.SendAsync(HttpMethod.Patch, $"taskfolders/{Id(aliceList)}", new { Name = "mine" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.SendAsync(HttpMethod.Get, $"tasks?parentFolderId={Uri.EscapeDataString(Id(aliceList))}")).Status);
    }

    [Fact]
    public async Task Realtime_stream_sends_keepalives_and_other_devices_changes()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Device.Api + "realtime");
        req.Headers.Add("Long-Polling", "true");
        using var res = await _b.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        Assert.Equal("text/event-stream", res.Content.Headers.ContentType!.MediaType);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));

        Assert.Equal("{\"Type\":\"KeepAlive\"}", await reader.ReadLineAsync(TestContext.Current.CancellationToken));

        var list = await _a.PostAsync("taskfolders", new { Name = "Live" });
        JsonNode? evt;
        do
        {
            var line = await reader.ReadLineAsync(TestContext.Current.CancellationToken).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            evt = JsonNode.Parse(line!);
        } while (S(evt!["Type"]) == "KeepAlive");

        Assert.Equal(Id(list), Id(evt));
        Assert.Equal("Created", S(evt["Operation"]));
        Assert.Equal("TaskFolder", S(evt["Type"]));
        Assert.Equal("aaaaaaaaaaaaaaaa", S(evt["RequestId"]));
        Assert.Equal("Live", S(evt["Payload"]!["Name"]));
    }

    [Fact]
    public async Task Realtime_stream_ends_when_the_server_stops()
    {
        // An open stream must not hold up shutdown (IIS gives up after its shutdownTimeLimit and the files stay
        // locked), so it ends as soon as the app is stopping.
        using var req = new HttpRequestMessage(HttpMethod.Get, Device.Api + "realtime");
        using var res = await _b.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        Assert.Equal("{\"Type\":\"KeepAlive\"}", await reader.ReadLineAsync(TestContext.Current.CancellationToken));

        var lifetime = (Microsoft.Extensions.Hosting.IHostApplicationLifetime)_server.Services
            .GetService(typeof(Microsoft.Extensions.Hosting.IHostApplicationLifetime))!;
        lifetime.StopApplication();

        // keepalives come every 0.5 s here, so read until the end of the stream (null), well before 4 minutes
        var ended = Task.Run(async () =>
        {
            while (await reader.ReadLineAsync(TestContext.Current.CancellationToken) != null)
            {
            }
        }, TestContext.Current.CancellationToken);
        await ended.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }
}
