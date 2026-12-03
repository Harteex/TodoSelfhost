using System.Net;
using System.Text.Json.Nodes;

namespace TodoServer.Tests;

/// <summary>Shared lists between two users (docs/protocol.md "Shared lists"): Alice owns, Bob joins.</summary>
public sealed class SharingTests : IAsyncLifetime
{
    private readonly TestServer _server = new(new Dictionary<string, string> { ["Todo:RealtimeKeepAlive"] = "00:00:00.5" });
    private Device _alice = null!;
    private Device _bob = null!;
    private string _aliceList = null!; // Alice's list "Groceries" with task "Milk" (one step)
    private string _aliceMilk = null!;

    public async ValueTask InitializeAsync()
    {
        await _server.CreateUserAsync();
        await _server.CreateUserAsync("bob", "bob's long password", "Bob", "<Builder>");
        _alice = await Device.SignInAsync(_server, "aaaaaaaaaaaaaaaa");
        _bob = await Device.SignInAsync(_server, "bbbbbbbbbbbbbbbb", "bob", "bob's long password");
        _aliceList = Id(await _alice.PostAsync("taskfolders", new { Name = "Groceries" }));
        _aliceMilk = Id(await _alice.PostAsync($"taskfolders/{_aliceList}/tasks", Task("Milk")));
        await _alice.PostAsync($"tasks/{_aliceMilk}/subtasks", new { Subject = "Lactose free", IsCompleted = false });
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private static string Id(JsonNode? n) => n!["Id"]!.GetValue<string>();
    private static string? S(JsonNode? n) => n?.GetValue<string>();
    private static object Task(string subject) => new { Subject = subject, Status = "NotStarted", Importance = "Normal" };

    private static JsonNode ById(JsonArray items, string id) => items.Single(i => Id(i) == id)!;
    private static JsonNode BySubject(JsonArray items, string subject) => items.Single(i => S(i!["Subject"]) == subject)!;

    private async Task<string> ShareAsync()
    {
        var folder = await _alice.OkAsync(HttpMethod.Post, "invitations", new { TaskFolderId = _aliceList });
        return S(folder["SharingLink"])!.Split("InvitationToken=")[1];
    }

    /// <summary>Shares Alice's list, Bob joins; returns Bob's list id and the token.</summary>
    private async Task<(string BobList, string Token)> ShareAndJoinAsync()
    {
        var token = await ShareAsync();
        var folder = await _bob.PostAsync("invitations/accept", new { InvitationToken = token, OrderDateTime = "2026-12-03T09:08:39.0000000Z" });
        return (Id(folder), token);
    }

    private async Task<string> UserIdAsync(Device d) => S((await d.OkAsync(HttpMethod.Get, "https://todo.test/v1.0/me"))["id"])!;

    [Fact]
    public async Task Share_and_join_gives_the_member_an_own_copy()
    {
        Assert.Empty(await _bob.SyncFoldersAsync().ContinueWith(t => t.Result.Where(f => S(f!["Name"]) == "Groceries").ToList()));
        var aliceFolders = await _alice.SyncFoldersAsync();

        var shared = await _alice.OkAsync(HttpMethod.Post, "invitations", new { TaskFolderId = _aliceList });
        Assert.True(shared["IsSharedFolder"]!.GetValue<bool>());
        Assert.Equal("Open", S(shared["SharingStatus"]));
        Assert.StartsWith("https://todo.test/sharing?InvitationToken=", S(shared["SharingLink"]));
        Assert.Equal("Open", S(ById(await _alice.SyncFoldersAsync(), _aliceList)["SharingStatus"]));
        var token = S(shared["SharingLink"])!.Split("InvitationToken=")[1];

        // sharing again returns the same link
        Assert.Equal(S(shared["SharingLink"]), S((await _alice.OkAsync(HttpMethod.Post, "invitations", new { TaskFolderId = _aliceList }))["SharingLink"]));

        var info = await _bob.OkAsync(HttpMethod.Get, $"invitations/{token}");
        Assert.Equal("Groceries", S(info["FolderDisplayName"]));
        Assert.Equal("Alice Andersson", S(info["OwnerDisplayName"]));
        Assert.False(info["IsCrossTenant"]!.GetValue<bool>());

        var bobFolder = await _bob.PostAsync("invitations/accept", new { InvitationToken = token, OrderDateTime = "2026-12-03T09:08:39.0000000Z" });
        var bobList = Id(bobFolder);
        Assert.NotEqual(_aliceList, bobList);
        Assert.False(bobFolder["IsOwner"]!.GetValue<bool>());
        Assert.True(bobFolder["IsSharedFolder"]!.GetValue<bool>());
        Assert.Equal("Groceries", S(bobFolder["Name"]));
        Assert.Equal("2026-12-03T09:08:39.0000000Z", S(bobFolder["OrderDateTime"]));
        Assert.Equal(S(shared["SharingLink"]), S(bobFolder["SharingLink"]));

        // joining again (or opening the link once more) gives the same copy
        Assert.Equal(bobList, Id(await _bob.PostAsync("invitations/accept", new { InvitationToken = token })));

        Assert.Contains(await _bob.SyncFoldersAsync(), f => Id(f) == bobList);
        var bobMilk = BySubject(await _bob.SyncTasksAsync(bobList), "Milk");
        Assert.NotEqual(_aliceMilk, Id(bobMilk));
        Assert.Equal(bobList, S(bobMilk["ParentFolderId"]));
        var aliceStep = (await _alice.OkAsync(HttpMethod.Get, $"tasks/{_aliceMilk}"))["Subtasks"]![0]!;
        Assert.Equal(Id(aliceStep), Id(bobMilk["Subtasks"]![0])); // steps keep their Id in every copy

        foreach (var (d, list) in new[] { (_alice, _aliceList), (_bob, bobList) })
        {
            var members = (await d.OkAsync(HttpMethod.Get, $"taskfolders/{list}/SharingInfo"))["MemberList"]!.AsArray();
            Assert.Equal(2, members.Count);
            Assert.All(members, m => Assert.Equal(list, S(m!["TaskFolderId"])));
            Assert.Equal("Alice Andersson", S(members.Single(m => m!["IsOwner"]!.GetValue<bool>())!["DisplayName"]));
            Assert.Equal("Bob <Builder>", S(members.Single(m => !m!["IsOwner"]!.GetValue<bool>())!["DisplayName"]));
        }
        Assert.Equal(2, (await _alice.OkAsync(HttpMethod.Get, $"taskfolders/{_aliceList}/members"))["Value"]!.AsArray().Count);
    }

    [Fact]
    public async Task Task_changes_reach_the_other_member_except_my_day_and_reminders()
    {
        var (bobList, _) = await ShareAndJoinAsync();
        await _alice.SyncTasksAsync(_aliceList);
        var bobMilk = Id(BySubject(await _bob.SyncTasksAsync(bobList), "Milk"));
        var bobUser = await UserIdAsync(_bob);

        // Bob adds a task: Alice gets her own copy, created by Bob
        var bread = await _bob.PostAsync($"taskfolders/{bobList}/tasks", Task("Bread"));
        var aliceBread = BySubject(await _alice.SyncTasksAsync(_aliceList), "Bread");
        Assert.NotEqual(Id(bread), Id(aliceBread));
        Assert.Equal(_aliceList, S(aliceBread["ParentFolderId"]));
        Assert.Equal(bobUser, S(aliceBread["CreatedByUser"]!["Id"]));

        // Alice stars Milk, adds it to her My Day and sets a reminder: Bob gets the star only
        await _alice.PatchAsync($"tasks/{_aliceMilk}", new { Importance = "High", CommittedDay = "2026-12-03", CommittedOrder = "2026-12-03T10:00:00.0000000Z" });
        await _alice.PatchAsync($"tasks/{_aliceMilk}", new { IsReminderOn = true, ReminderDateTime = new { DateTime = "2026-12-04T08:00:00.0000000Z", TimeZone = "UTC" } });
        var milkForBob = BySubject(await _bob.SyncTasksAsync(bobList), "Milk");
        Assert.Equal("High", S(milkForBob["Importance"]));
        Assert.Null(milkForBob["CommittedDay"]);
        Assert.False(milkForBob["IsReminderOn"]!.GetValue<bool>());
        Assert.Null(milkForBob["ReminderDateTime"]);

        // Bob adds My Day for himself and a step and a note: Alice keeps her own My Day and reminder
        await _bob.PatchAsync($"tasks/{bobMilk}", new { CommittedDay = "2026-12-05" });
        await _bob.PostAsync($"tasks/{bobMilk}/subtasks", new { Subject = "Two litres", IsCompleted = false });
        await _bob.PatchAsync($"tasks/{bobMilk}", new { Body = new { Content = "<div>note from Bob</div>", ContentType = "HTML" } });
        var milkForAlice = (await _alice.OkAsync(HttpMethod.Get, $"tasks/{_aliceMilk}"));
        Assert.Equal("2026-12-03T00:00:00Z", S(milkForAlice["CommittedDay"]));
        Assert.True(milkForAlice["IsReminderOn"]!.GetValue<bool>());
        Assert.Equal(2, milkForAlice["Subtasks"]!.AsArray().Count);
        Assert.Contains("note from Bob", S(milkForAlice["Body"]!["Content"]));
        Assert.Equal("2026-12-05T00:00:00Z", S((await _bob.OkAsync(HttpMethod.Get, $"tasks/{bobMilk}"))["CommittedDay"]));

        // Bob ticks a step and completes Bread
        var stepId = Id(milkForAlice["Subtasks"]![0]);
        await _bob.PatchAsync($"tasks/{bobMilk}/subtasks/{stepId}", new { IsCompleted = true });
        await _bob.PatchAsync($"tasks/{Id(bread)}", new { Status = "Completed" });
        var aliceTasks = await _alice.SyncTasksAsync(_aliceList);
        Assert.True(ById(aliceTasks, _aliceMilk)["Subtasks"]![0]!["IsCompleted"]!.GetValue<bool>());
        Assert.Equal("Completed", S(BySubject(aliceTasks, "Bread")["Status"]));
        Assert.Equal(bobUser, S(BySubject(aliceTasks, "Bread")["CompletedByUser"]!["Id"]));

        // Bob deletes Milk: Alice's copy is deleted too
        await _bob.DeleteAsync($"tasks/{bobMilk}");
        var delta = await _alice.SyncTasksAsync(_aliceList);
        Assert.Contains(delta, t => Id(t) == _aliceMilk && S(t!["Reason"]) == "deleted");
        Assert.Equal(HttpStatusCode.NotFound, (await _alice.SendAsync(HttpMethod.Get, $"tasks/{_aliceMilk}")).Status);
    }

    [Fact]
    public async Task Only_the_owner_sets_name_and_theme_position_stays_personal()
    {
        var (bobList, _) = await ShareAndJoinAsync();
        await _bob.SyncFoldersAsync();

        await _alice.PatchAsync($"taskfolders/{_aliceList}", new { Name = "Food", ThemeColor = "dark_green", OrderDateTime = "2026-01-01T00:00:00Z" });
        var bobFolder = ById(await _bob.SyncFoldersAsync(), bobList);
        Assert.Equal("Food", S(bobFolder["Name"]));
        Assert.Equal("dark_green", S(bobFolder["ThemeColor"]));
        Assert.Equal("2026-12-03T09:08:39.0000000Z", S(bobFolder["OrderDateTime"]));

        var patched = await _bob.PatchAsync($"taskfolders/{bobList}", new { Name = "Mine", OrderDateTime = "2027-05-05T00:00:00Z", SharingStatus = "Closed" });
        Assert.Equal("Food", S(patched["Name"]));
        Assert.Equal("2027-05-05T00:00:00Z", S(patched["OrderDateTime"]));
        Assert.Equal("Open", S(patched["SharingStatus"]));
        var alice = await _alice.OkAsync(HttpMethod.Get, $"taskfolders/{_aliceList}");
        Assert.Equal("Food", S(alice["Name"]));
        Assert.Equal("2026-01-01T00:00:00Z", S(alice["OrderDateTime"]));
    }

    [Fact]
    public async Task Recurring_task_completed_by_a_member_advances_for_everyone()
    {
        var (bobList, _) = await ShareAndJoinAsync();
        var weekly = await _alice.PostAsync($"taskfolders/{_aliceList}/tasks", new
        {
            Subject = "Bins", Status = "NotStarted",
            DueDateTime = new { DateTime = "2027-01-01", TimeZone = "Europe/Berlin" },
            Recurrence = new { FirstDayOfWeek = "Sunday", Interval = 1, IntervalType = (string?)null, RecurrenceType = "Weekly", WeekDays = new[] { "Friday" } },
        });
        await _alice.SyncTasksAsync(_aliceList);
        var bobBins = Id(BySubject(await _bob.SyncTasksAsync(bobList), "Bins"));

        var advanced = await _bob.PatchAsync($"tasks/{bobBins}", new { Status = "Completed" });
        Assert.Equal("2027-01-08", S(advanced["DueDate"]));

        var aliceTasks = await _alice.SyncTasksAsync(_aliceList);
        var bins = aliceTasks.Where(t => S(t!["Subject"]) == "Bins").ToList();
        Assert.Equal(2, bins.Count);
        var mine = bins.Single(t => Id(t) == Id(weekly))!;
        Assert.Equal("NotStarted", S(mine["Status"]));
        Assert.Equal("2027-01-08", S(mine["DueDate"]));
        var done = bins.Single(t => Id(t) != Id(weekly))!;
        Assert.Equal("Completed", S(done["Status"]));
        Assert.Equal("2027-01-01", S(done["DueDate"]));
        Assert.Equal(await UserIdAsync(_bob), S(done["CompletedByUser"]!["Id"]));
        Assert.Equal(2, (await _bob.SyncTasksAsync(bobList)).Count(t => S(t!["Subject"]) == "Bins"));
    }

    [Fact]
    public async Task Moving_a_task_in_and_out_of_a_shared_list()
    {
        var (bobList, _) = await ShareAndJoinAsync();
        var other = Id(await _alice.PostAsync("taskfolders", new { Name = "Private" }));
        var task = Id(await _alice.PostAsync($"taskfolders/{other}/tasks", Task("Move me")));
        await _bob.SyncTasksAsync(bobList);

        await _alice.PatchAsync($"tasks/{task}", new { ParentFolderId = _aliceList });
        var bobCopy = Id(BySubject(await _bob.SyncTasksAsync(bobList), "Move me"));

        await _alice.PatchAsync($"tasks/{task}", new { ParentFolderId = other });
        var delta = await _bob.SyncTasksAsync(bobList);
        Assert.Contains(delta, t => Id(t) == bobCopy && S(t!["Reason"]) == "deleted");
        Assert.Equal(HttpStatusCode.NotFound, (await _bob.SendAsync(HttpMethod.Get, $"tasks/{bobCopy}")).Status);

        // later changes in the private list stay private
        await _alice.PatchAsync($"tasks/{task}", new { Subject = "Moved" });
        Assert.Empty(await _bob.SyncTasksAsync(bobList));
    }

    [Fact]
    public async Task Removed_member_loses_the_list_at_once()
    {
        var (bobList, _) = await ShareAndJoinAsync();
        await _bob.SyncFoldersAsync();
        var bobMilk = Id(BySubject(await _bob.SyncTasksAsync(bobList), "Milk"));

        await _alice.DeleteAsync($"taskfolders/{_aliceList}/members/{await UserIdAsync(_bob)}");

        Assert.Contains(await _bob.SyncFoldersAsync(), f => Id(f) == bobList && S(f!["Reason"]) == "deleted");
        Assert.Equal(HttpStatusCode.NotFound, (await _bob.SendAsync(HttpMethod.Patch, $"tasks/{bobMilk}", new { Subject = "x" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _bob.SendAsync(HttpMethod.Post, $"taskfolders/{bobList}/tasks", Task("late"))).Status);
        Assert.DoesNotContain((await _alice.SyncTasksAsync(_aliceList)), t => S(t!["Subject"]) == "late");
        Assert.Single((await _alice.OkAsync(HttpMethod.Get, $"taskfolders/{_aliceList}/SharingInfo"))["MemberList"]!.AsArray());
    }

    [Fact]
    public async Task Member_leaving_deletes_only_their_copy()
    {
        var (bobList, _) = await ShareAndJoinAsync();
        await _bob.DeleteAsync($"taskfolders/{bobList}");

        Assert.Single((await _alice.OkAsync(HttpMethod.Get, $"taskfolders/{_aliceList}/SharingInfo"))["MemberList"]!.AsArray());
        Assert.Contains(await _alice.SyncTasksAsync(_aliceList), t => Id(t) == _aliceMilk);
        Assert.DoesNotContain(await _bob.SyncFoldersAsync(), f => Id(f) == bobList);
    }

    [Fact]
    public async Task Only_the_owner_removes_members()
    {
        var (bobList, _) = await ShareAndJoinAsync();
        var (status, json) = await _bob.SendAsync(HttpMethod.Delete, $"taskfolders/{bobList}/members/{await UserIdAsync(_alice)}");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("AccessDenied", S(json!["error"]!["code"]));
    }

    [Fact]
    public async Task Limit_access_closes_the_link_and_opening_again_makes_a_new_one()
    {
        var (bobList, token) = await ShareAndJoinAsync();
        await _bob.SyncFoldersAsync();

        var closed = await _alice.PatchAsync($"taskfolders/{_aliceList}", new { SharingStatus = "Closed" });
        Assert.Equal("Closed", S(closed["SharingStatus"]));
        var (status, json) = await _bob.SendAsync(HttpMethod.Get, $"invitations/{token}");
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("itemNotFound", S(json!["error"]!["code"]));
        Assert.Equal("Closed", S(ById(await _bob.SyncFoldersAsync(), bobList)["SharingStatus"]));

        var open = await _alice.PatchAsync($"taskfolders/{_aliceList}", new { SharingStatus = "Open" });
        var newToken = S(open["SharingLink"])!.Split("InvitationToken=")[1];
        Assert.NotEqual(token, newToken);
        Assert.Equal(HttpStatusCode.NotFound, (await _bob.SendAsync(HttpMethod.Get, $"invitations/{token}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await _bob.SendAsync(HttpMethod.Get, $"invitations/{newToken}")).Status);
        Assert.Equal(S(open["SharingLink"]), S(ById(await _bob.SyncFoldersAsync(), bobList)["SharingLink"]));
    }

    [Fact]
    public async Task Stop_sharing_removes_everyone_and_unshares_the_list()
    {
        var (bobList, token) = await ShareAndJoinAsync();
        await _bob.SyncFoldersAsync();

        await _alice.DeleteAsync($"invitations/{token}");

        Assert.Contains(await _bob.SyncFoldersAsync(), f => Id(f) == bobList && S(f!["Reason"]) == "deleted");
        var alice = await _alice.OkAsync(HttpMethod.Get, $"taskfolders/{_aliceList}");
        Assert.False(alice["IsSharedFolder"]!.GetValue<bool>());
        Assert.Equal("NotShared", S(alice["SharingStatus"]));
        Assert.Null(alice["SharingLink"]);
        Assert.Equal(HttpStatusCode.NotFound, (await _bob.SendAsync(HttpMethod.Post, "invitations/accept", new { InvitationToken = token })).Status);
        Assert.Empty((await _alice.OkAsync(HttpMethod.Get, $"taskfolders/{_aliceList}/SharingInfo"))["MemberList"]!.AsArray());

        // sharing again works, with a new link
        Assert.NotEqual(token, await ShareAsync());
    }

    [Fact]
    public async Task Owner_deleting_the_list_deletes_it_for_everyone()
    {
        var (bobList, token) = await ShareAndJoinAsync();
        await _bob.SyncFoldersAsync();
        await _alice.DeleteAsync($"taskfolders/{_aliceList}");
        Assert.Contains(await _bob.SyncFoldersAsync(), f => Id(f) == bobList && S(f!["Reason"]) == "deleted");
        Assert.Equal(HttpStatusCode.NotFound, (await _bob.SendAsync(HttpMethod.Get, $"invitations/{token}")).Status);
    }

    [Fact]
    public async Task Assignments_are_shared()
    {
        var (bobList, _) = await ShareAndJoinAsync();
        var bobUser = await UserIdAsync(_bob);
        var assignment = await _alice.PostAsync($"tasks/{_aliceMilk}/assignments",
            new { OrderDateTime = "2026-12-03T11:28:17.6850000Z", Assignee = new { Id = bobUser } });
        Assert.Equal(bobUser, S(assignment["Assignee"]!["Id"]));
        Assert.Equal(await UserIdAsync(_alice), S(assignment["Assigner"]!["Id"]));

        var bobMilk = BySubject(await _bob.SyncTasksAsync(bobList), "Milk");
        Assert.Equal(Id(assignment), Id(bobMilk["Assignments"]![0]));

        await _bob.DeleteAsync($"tasks/{Id(bobMilk)}/assignments/{Id(assignment)}");
        Assert.Empty((await _alice.OkAsync(HttpMethod.Get, $"tasks/{_aliceMilk}"))["Assignments"]!.AsArray());
    }

    [Fact]
    public async Task Member_gets_realtime_events_with_their_own_copy()
    {
        var (bobList, _) = await ShareAndJoinAsync();
        using var req = new HttpRequestMessage(HttpMethod.Get, Device.Api + "realtime");
        using var res = await _bob.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));

        await _alice.PostAsync($"taskfolders/{_aliceList}/tasks", Task("Eggs"));
        JsonNode? evt;
        do
        {
            var line = await reader.ReadLineAsync(TestContext.Current.CancellationToken).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            evt = JsonNode.Parse(line!);
        } while (S(evt!["Type"]) == "KeepAlive");

        Assert.Equal("Task", S(evt["Type"]));
        Assert.Equal("Created", S(evt["Operation"]));
        Assert.Equal("Eggs", S(evt["Payload"]!["Subject"]));
        Assert.Equal(bobList, S(evt["Payload"]!["ParentFolderId"]));
        Assert.Equal(Id(evt["Payload"]), S(evt["Id"]));
    }

    [Fact]
    public async Task Bad_invitations_and_the_default_list()
    {
        var (status, json) = await _bob.SendAsync(HttpMethod.Get, "invitations/nope");
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("itemNotFound", S(json!["error"]!["code"]));
        Assert.Equal(HttpStatusCode.NotFound, (await _bob.SendAsync(HttpMethod.Post, "invitations/accept", new { InvitationToken = "nope" })).Status);

        var defaultList = Id((await _alice.SyncFoldersAsync()).Single(f => f!["IsDefaultFolder"]!.GetValue<bool>()));
        Assert.Equal(HttpStatusCode.BadRequest, (await _alice.SendAsync(HttpMethod.Post, "invitations", new { TaskFolderId = defaultList })).Status);

        // someone else's list can't be shared or looked at
        Assert.Equal(HttpStatusCode.NotFound, (await _bob.SendAsync(HttpMethod.Post, "invitations", new { TaskFolderId = _aliceList })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _bob.SendAsync(HttpMethod.Get, $"taskfolders/{_aliceList}/SharingInfo")).Status);

        // an unshared list has no members
        Assert.Empty((await _alice.OkAsync(HttpMethod.Get, $"taskfolders/{_aliceList}/SharingInfo"))["MemberList"]!.AsArray());
    }

    [Fact]
    public async Task Sharing_page_hands_the_token_to_the_app()
    {
        var token = await ShareAsync();
        await _alice.PatchAsync($"taskfolders/{_aliceList}", new { Name = "<b>Groceries</b>" });
        var c = _server.Client("https://todo.test");

        var res = await c.GetAsync($"/sharing?InvitationToken={token}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains($"href=\"todo-selfhost://sharing?InvitationToken={token}\"", html);
        Assert.Contains("&lt;b&gt;Groceries&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>Groceries", html);
        Assert.Contains("Alice Andersson", html);
        Assert.Contains("default-src 'none'", res.Headers.GetValues("Content-Security-Policy").Single());

        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/sharing?InvitationToken=nope", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/sharing", TestContext.Current.CancellationToken)).StatusCode);
    }
}
