using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TodoServer.Data;

namespace TodoServer.Sync;

/// <summary>Who is calling: the signed-in user, the app instance (X-Todo-Request-Id header) and the server's
/// public origin (https://host[/path], for links such as the sharing link).</summary>
public sealed record SyncContext(int UserPk, string UserId, string? RequestId, string Origin = "");

/// <summary>An error the app understands: {"error":{"code":..,"message":..}} (codes from syncnetgsw/b2).</summary>
public sealed class SyncException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;

    public static SyncException ItemNotFound() =>
        new(StatusCodes.Status404NotFound, "ErrorItemNotFound", "The specified object was not found in the store.");

    public static SyncException FolderNotFound() =>
        new(StatusCodes.Status404NotFound, "FolderNotFound", "The specified folder was not found.");

    public static SyncException SyncStateNotFound() =>
        new(StatusCodes.Status400BadRequest, "SyncStateNotFound", "The sync state is invalid. Resync.");

    public static SyncException BadRequest(string message) =>
        new(StatusCodes.Status400BadRequest, "ErrorInvalidRequest", message);
}

/// <summary>Serialises all sync writes and delta reads (one process, two users: a single lock is plenty).
/// Change numbers are therefore assigned and committed in order, so a delta never skips a change.
/// It also covers writes into other users' copies of a shared list.</summary>
public sealed class SyncLock
{
    public SemaphoreSlim Semaphore { get; } = new(1, 1);
}

public sealed record DeltaResult(JsonArray Value, string Token);

/// <summary>Lists (TaskFolder), tasks with their steps, folder groups and settings, with delta sync.
/// Shared lists: SyncStore.Sharing.cs.</summary>
public sealed partial class SyncStore(TodoDbContext db, SyncLock syncLock, RealtimeHub hub, TimeProvider time)
{
    public const string TypeFolder = "TaskFolder";
    public const string TypeTask = "Task";
    public const string TypeGroup = "FolderGroup";
    public const string TypeSetting = "Setting";

    private static readonly HashSet<string> FolderOwned =
        ["Id", "ChangeKey", "IsDefaultFolder", "IsOwner", "IsSharedFolder", "SharingLink", "SharingStatus"];
    private static readonly HashSet<string> TaskOwned =
    [
        "Id", "ChangeKey", "CreatedDateTime", "LastModifiedDateTime", "CreatedByUser", "CompletedByUser",
        "CreatedByRequestId", "Subtasks", "Assignments", "LinkedEntities", "DueDate",
    ];
    private static readonly HashSet<string> SubtaskOwned = ["Id", "CreatedDateTime", "CompletedDateTime"];
    private static readonly HashSet<string> GroupOwned = ["Id"];

    private readonly List<(int UserPk, RealtimeEvent Event)> _pending = [];
    private User? _user;

    private string Now() => SyncJson.Timestamp(time.GetUtcNow());

    private DateOnly Today() => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    /// <summary>Runs <paramref name="action"/> under the lock in a transaction, then publishes realtime events.</summary>
    private async Task<T> WriteAsync<T>(SyncContext ctx, Func<Task<T>> action)
    {
        await syncLock.Semaphore.WaitAsync();
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            _user = await db.Users.SingleAsync(u => u.Id == ctx.UserPk);
            await EnsureDefaultFolderAsync(ctx);
            await db.SaveChangesAsync(); // queries in the action must see it
            var result = await action();
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            foreach (var (userPk, e) in _pending)
                hub.Publish(userPk, e);
            return result;
        }
        finally
        {
            _pending.Clear();
            _user = null;
            db.ChangeTracker.Clear();
            syncLock.Semaphore.Release();
        }
    }

    /// <summary>Next change number of a user's sync data (the caller's, or another member's for shared lists).</summary>
    private long NextSeq(int userPk) =>
        userPk == _user!.Id ? ++_user.ChangeSeq : ++(db.Users.Find(userPk) ?? throw new InvalidOperationException("no user")).ChangeSeq;

    private void Notify(SyncContext ctx, string id, string operation, string type, JsonObject? payload) =>
        Notify(ctx.UserPk, ctx, id, operation, type, payload);

    /// <summary>A realtime event for <paramref name="userPk"/>'s apps, caused by the caller's request.</summary>
    private void Notify(int userPk, SyncContext ctx, string id, string operation, string type, JsonObject? payload) =>
        _pending.Add((userPk, new RealtimeEvent(id, ctx.RequestId, operation, type, payload?.DeepClone().AsObject())));

    /// <summary>Every account has exactly one default list "Tasks" (IsDefaultFolder).</summary>
    private async Task EnsureDefaultFolderAsync(SyncContext ctx)
    {
        if (await db.Items.AnyAsync(i => i.UserPk == ctx.UserPk && i.Kind == ItemKind.Folder))
            return;
        if (await db.Tombstones.AnyAsync(t => t.UserPk == ctx.UserPk && t.Kind == ItemKind.Folder))
            return; // the user has synced before; never resurrect a list
        var id = SyncJson.NewId();
        db.Items.Add(new SyncItem
        {
            UserPk = ctx.UserPk,
            Kind = ItemKind.Folder,
            ItemId = id,
            Seq = NextSeq(ctx.UserPk),
            Json = SyncJson.Serialize(SyncJson.NewFolder(id, "Tasks", isDefault: true)),
        });
    }

    // ------------------------------------------------------------------ delta

    /// <summary>All items of a collection (no token), or the changes and deletions since the token.</summary>
    public Task<DeltaResult> DeltaAsync(SyncContext ctx, ItemKind kind, string? folderId, string? token) =>
        WriteAsync(ctx, async () =>
        {
            if (kind == ItemKind.Task)
                await RequireFolderAsync(ctx, folderId);

            // Token = "<database id>.<change seq>". A token from another database (e.g. before a backup was
            // restored) or from the future makes the app do a full resync.
            var databaseId = await DatabaseIdAsync();
            long since = 0;
            if (token is not null &&
                (!TryParseToken(token, databaseId, out since) || since > _user!.ChangeSeq))
                throw SyncException.SyncStateNotFound();

            var value = new JsonArray();
            if (token is not null)
            {
                var deleted = await db.Tombstones
                    .Where(t => t.UserPk == ctx.UserPk && t.Kind == kind && t.FolderId == folderId && t.Seq > since)
                    .OrderBy(t => t.Seq).Select(t => t.ItemId).ToListAsync();
                foreach (var id in deleted)
                    value.Add(SyncJson.Deleted(id));
            }

            var items = await db.Items
                .Where(i => i.UserPk == ctx.UserPk && i.Kind == kind && i.FolderId == folderId && i.Seq > since)
                .OrderBy(i => i.Seq).Select(i => i.Json).ToListAsync();
            foreach (var json in items)
                value.Add(SyncJson.Parse(json));

            return new DeltaResult(value, $"{databaseId}.{_user!.ChangeSeq.ToString(CultureInfo.InvariantCulture)}");
        });

    private static bool TryParseToken(string token, string databaseId, out long seq)
    {
        seq = 0;
        var dot = token.LastIndexOf('.');
        return dot > 0 && token[..dot] == databaseId &&
               long.TryParse(token[(dot + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out seq);
    }

    /// <summary>This database's id (created on first use). <c>TodoServer backup</c> gives each copy a new one.</summary>
    private async Task<string> DatabaseIdAsync()
    {
        var row = await db.ServerInfo.FindAsync(ServerInfo.DatabaseIdKey);
        if (row is null)
        {
            row = new ServerInfo { Key = ServerInfo.DatabaseIdKey, Value = SyncJson.NewId() };
            db.ServerInfo.Add(row);
        }
        return row.Value;
    }

    // ------------------------------------------------------------------ helpers

    private async Task<SyncItem> FindAsync(SyncContext ctx, ItemKind kind, string id, Func<SyncException>? notFound = null) =>
        await db.Items.SingleOrDefaultAsync(i => i.UserPk == ctx.UserPk && i.Kind == kind && i.ItemId == id)
        ?? throw (notFound ?? SyncException.ItemNotFound)();

    private async Task RequireFolderAsync(SyncContext ctx, string? folderId)
    {
        if (folderId is null || !await db.Items.AnyAsync(i =>
                i.UserPk == ctx.UserPk && i.Kind == ItemKind.Folder && i.ItemId == folderId))
            throw SyncException.FolderNotFound();
    }

    private void Save(SyncItem item, JsonObject json)
    {
        item.Seq = NextSeq(item.UserPk);
        item.Json = SyncJson.Serialize(json);
    }

    private SyncItem Insert(int userPk, ItemKind kind, string id, string? folderId, JsonObject json, string? shareKey = null)
    {
        var item = new SyncItem { UserPk = userPk, Kind = kind, ItemId = id, FolderId = folderId, Json = "", ShareKey = shareKey };
        Save(item, json);
        db.Items.Add(item);
        // An item that comes back into a scope (task moved back) must not also be reported deleted there.
        db.Tombstones.Where(t => t.UserPk == userPk && t.Kind == kind && t.ItemId == id && t.FolderId == folderId)
            .ExecuteDelete();
        return item;
    }

    private void Bury(int userPk, ItemKind kind, string id, string? folderId) =>
        db.Tombstones.Add(new Tombstone { UserPk = userPk, Kind = kind, ItemId = id, FolderId = folderId, Seq = NextSeq(userPk) });

    private static JsonObject Body(JsonObject? body) => body ?? throw SyncException.BadRequest("JSON body required");

    // ------------------------------------------------------------------ folders (lists)

    public Task<JsonObject> GetAsync(SyncContext ctx, ItemKind kind, string id) =>
        WriteAsync(ctx, async () => SyncJson.Parse((await FindAsync(ctx, kind, id)).Json));

    public Task<JsonObject> CreateFolderAsync(SyncContext ctx, JsonObject? body) =>
        WriteAsync(ctx, () =>
        {
            var id = SyncJson.NewId();
            var folder = SyncJson.NewFolder(id, "", isDefault: false);
            SyncJson.Merge(folder, Body(body), FolderOwned);
            Insert(ctx.UserPk, ItemKind.Folder, id, null, folder);
            Notify(ctx, id, "Created", TypeFolder, folder);
            return Task.FromResult(folder);
        });

    public Task<JsonObject> PatchFolderAsync(SyncContext ctx, string id, JsonObject? body) =>
        WriteAsync(ctx, async () =>
        {
            var item = await FindAsync(ctx, ItemKind.Folder, id, SyncException.FolderNotFound);
            var folder = SyncJson.Parse(item.Json);
            var request = Body(body);
            var share = await ShareOfFolderAsync(ctx.UserPk, id);
            if (share is not null && !share.Value.Me.IsOwner)
            {
                // Name and theme belong to the owner (the app offers no rename to members).
                foreach (var key in SharedFolderFields)
                    request.Remove(key);
            }
            SyncJson.Merge(folder, request, FolderOwned);
            bool owner = share is not null && share.Value.Me.IsOwner;
            if (owner)
                ApplySharingStatus(ctx, share!.Value.Folder, folder, request);
            folder["ChangeKey"] = SyncJson.NewChangeKey();
            Save(item, folder);
            Notify(ctx, id, "Updated", TypeFolder, folder);
            if (owner)
                await CopySharedFolderFieldsAsync(ctx, share!.Value, folder);
            return folder;
        });

    public Task<bool> DeleteFolderAsync(SyncContext ctx, string id) =>
        WriteAsync(ctx, async () =>
        {
            var item = await FindAsync(ctx, ItemKind.Folder, id, SyncException.FolderNotFound);
            if (SyncJson.Bool(SyncJson.Parse(item.Json)["IsDefaultFolder"]))
                throw new SyncException(StatusCodes.Status400BadRequest, "CantDeleteDefaultFolder", "The default list can't be deleted.");
            if (await ShareOfFolderAsync(ctx.UserPk, id) is { } share)
            {
                if (!share.Me.IsOwner)
                {
                    // A member deleting their copy = leaving the list (that's the call the app makes).
                    await RemoveMemberAsync(ctx, share, share.Me);
                    return true;
                }
                await UnshareAsync(ctx, share); // the owner deletes it for everyone
            }
            DeleteFolderItem(ctx.UserPk, item);
            Notify(ctx, id, "Deleted", TypeFolder, null);
            return true;
        });

    /// <summary>Removes a list and its tasks from one user's data (with a tombstone for the list).</summary>
    private void DeleteFolderItem(int userPk, SyncItem folder)
    {
        db.Items.Remove(folder);
        // Its tasks go with it; devices drop them along with the list. Tasks loaded earlier in this request
        // (e.g. unlinked from a share) are deleted below, so they must not be saved afterwards.
        foreach (var e in db.ChangeTracker.Entries<SyncItem>().Where(e =>
                     e.Entity.UserPk == userPk && e.Entity.Kind == ItemKind.Task && e.Entity.FolderId == folder.ItemId).ToList())
            e.State = EntityState.Detached;
        db.Items.Where(i => i.UserPk == userPk && i.Kind == ItemKind.Task && i.FolderId == folder.ItemId).ExecuteDelete();
        db.Tombstones.Where(t => t.UserPk == userPk && t.Kind == ItemKind.Task && t.FolderId == folder.ItemId).ExecuteDelete();
        Bury(userPk, ItemKind.Folder, folder.ItemId, null);
    }

    // ------------------------------------------------------------------ folder groups

    public Task<JsonObject> CreateGroupAsync(SyncContext ctx, JsonObject? body) =>
        WriteAsync(ctx, () =>
        {
            var id = SyncJson.NewId();
            var group = SyncJson.NewGroup(id);
            SyncJson.Merge(group, Body(body), GroupOwned);
            Insert(ctx.UserPk, ItemKind.Group, id, null, group);
            Notify(ctx, id, "Created", TypeGroup, group);
            return Task.FromResult(group);
        });

    public Task<JsonObject> PatchGroupAsync(SyncContext ctx, string id, JsonObject? body) =>
        WriteAsync(ctx, async () =>
        {
            var item = await FindAsync(ctx, ItemKind.Group, id);
            var group = SyncJson.Parse(item.Json);
            SyncJson.Merge(group, Body(body), GroupOwned);
            Save(item, group);
            Notify(ctx, id, "Updated", TypeGroup, group);
            return group;
        });

    public Task<bool> DeleteGroupAsync(SyncContext ctx, string id) =>
        WriteAsync(ctx, async () =>
        {
            var item = await FindAsync(ctx, ItemKind.Group, id);
            db.Items.Remove(item);
            // Lists still in the group are ungrouped rather than refusing (MS: FolderGroupNotEmpty).
            var folders = await db.Items.Where(i => i.UserPk == ctx.UserPk && i.Kind == ItemKind.Folder).ToListAsync();
            foreach (var f in folders)
            {
                var folder = SyncJson.Parse(f.Json);
                if (SyncJson.Str(folder["ParentFolderGroupId"]) != id)
                    continue;
                folder["ParentFolderGroupId"] = null;
                folder["ChangeKey"] = SyncJson.NewChangeKey();
                Save(f, folder);
                Notify(ctx, f.ItemId, "Updated", TypeFolder, folder);
            }
            Bury(ctx.UserPk, ItemKind.Group, id, null);
            Notify(ctx, id, "Deleted", TypeGroup, null);
            return true;
        });

    // ------------------------------------------------------------------ tasks

    public Task<JsonObject> CreateTaskAsync(SyncContext ctx, string? folderId, JsonObject? body) =>
        WriteAsync(ctx, async () =>
        {
            var request = Body(body);
            folderId ??= SyncJson.Str(request["ParentFolderId"]);
            await RequireFolderAsync(ctx, folderId);
            var now = Now();
            var id = SyncJson.NewId();
            var task = SyncJson.NewTask(id, folderId!, ctx.UserId, ctx.RequestId, now);
            SyncJson.Merge(task, request, TaskOwned);
            task["ParentFolderId"] = folderId;
            if (request["Subtasks"] is JsonArray steps)
            {
                var list = new JsonArray();
                foreach (var s in steps.OfType<JsonObject>())
                    list.Add(NewSubtask(s, now));
                task["Subtasks"] = list;
            }
            ApplyStatus(ctx, task, wasCompleted: false);
            SyncJson.NormalizeTask(task);
            var item = Insert(ctx.UserPk, ItemKind.Task, id, folderId, task);
            Notify(ctx, id, "Created", TypeTask, task);
            await ShareTaskAsync(ctx, item, task);
            return task;
        });

    public Task<JsonObject> PatchTaskAsync(SyncContext ctx, string id, JsonObject? body) =>
        WriteAsync(ctx, async () =>
        {
            var request = Body(body);
            var item = await FindAsync(ctx, ItemKind.Task, id);
            var before = SyncJson.Parse(item.Json);
            var task = (JsonObject)before.DeepClone();
            SyncJson.Merge(task, request, TaskOwned);

            var newFolder = SyncJson.Str(task["ParentFolderId"]);
            if (newFolder != item.FolderId)
            {
                // Moving to another list keeps the Id; other devices see it vanish from the old list.
                await RequireFolderAsync(ctx, newFolder);
                Bury(ctx.UserPk, ItemKind.Task, id, item.FolderId);
                await db.Tombstones.Where(t => t.UserPk == ctx.UserPk && t.Kind == ItemKind.Task &&
                    t.ItemId == id && t.FolderId == newFolder).ExecuteDeleteAsync();
                // Out of a shared list: the other members lose it (it gets copies again if the new list is shared).
                await UnshareTaskAsync(ctx, item);
                item.FolderId = newFolder;
            }

            bool wasCompleted = SyncJson.Str(before["Status"]) == "Completed";
            ApplyStatus(ctx, task, wasCompleted);
            SyncJson.NormalizeTask(task);
            Touch(task);

            if (!wasCompleted && SyncJson.Str(task["Status"]) == "Completed" &&
                task["Recurrence"] is JsonObject rec && !IsFalse(rec["CompletingWillTriggerAnotherRecurrence"]))
            {
                var (copyItem, copy) = CompleteRecurring(ctx, item, before, task);
                await ShareTaskAsync(ctx, copyItem, copy);
            }

            Save(item, task);
            Notify(ctx, id, "Updated", TypeTask, task);
            await ShareTaskAsync(ctx, item, task);
            return task;
        });

    public Task<bool> DeleteTaskAsync(SyncContext ctx, string id) =>
        WriteAsync(ctx, async () =>
        {
            var item = await FindAsync(ctx, ItemKind.Task, id);
            db.Items.Remove(item);
            Bury(ctx.UserPk, ItemKind.Task, id, item.FolderId);
            Notify(ctx, id, "Deleted", TypeTask, null);
            await UnshareTaskAsync(ctx, item);
            return true;
        });

    private void Touch(JsonObject task)
    {
        task["ChangeKey"] = SyncJson.NewChangeKey();
        task["LastModifiedDateTime"] = Now();
    }

    private static bool IsFalse(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && !b;

    /// <summary>Completed tasks carry CompletedByUser and a completion day.</summary>
    private void ApplyStatus(SyncContext ctx, JsonObject task, bool wasCompleted)
    {
        if (SyncJson.Str(task["Status"]) == "Completed")
        {
            if (!wasCompleted || task["CompletedByUser"] is null)
                task["CompletedByUser"] = SyncJson.UserRef(ctx.UserId);
            if (task["CompletedDateTime"] is null)
                task["CompletedDateTime"] = SyncJson.DayDateTime(Recurrence.Format(Today()));
        }
        else
        {
            task["CompletedByUser"] = null;
            task["CompletedDateTime"] = null;
        }
    }

    /// <summary>
    /// What the service does when a recurring task is completed (seen in the captures): the task itself
    /// moves on to the next due date (same Id, not completed), and a new completed copy is created for the
    /// history (CompletingWillTriggerAnotherRecurrence:false). Returns the completed copy.
    /// </summary>
    private (SyncItem Item, JsonObject Copy) CompleteRecurring(SyncContext ctx, SyncItem item, JsonObject before, JsonObject task)
    {
        var now = Now();
        var copyId = SyncJson.NewId();
        var copy = (JsonObject)task.DeepClone();
        copy["Id"] = copyId;
        copy["ChangeKey"] = SyncJson.NewChangeKey();
        copy["CreatedDateTime"] = now;
        copy["LastModifiedDateTime"] = now;
        copy["CreatedWithLocalId"] = "";
        copy["Recurrence"]!["CompletingWillTriggerAnotherRecurrence"] = false;
        foreach (var s in ((JsonArray)copy["Subtasks"]!).OfType<JsonObject>())
            s["Id"] = Guid.NewGuid().ToString();
        var copyItem = Insert(ctx.UserPk, ItemKind.Task, copyId, item.FolderId, copy);
        Notify(ctx, copyId, "Created", TypeTask, copy);

        var dueStr = SyncJson.Str(task["DueDate"]) ?? SyncJson.DatePart(task["CompletedDateTime"]) ?? Recurrence.Format(Today());
        var due = Recurrence.ParseDate(dueStr);
        var next = Recurrence.Next((JsonObject)task["Recurrence"]!, due);
        task["Status"] = "NotStarted";
        task["CompletedDateTime"] = null;
        task["CompletedByUser"] = null;
        task["DueDateTime"] = SyncJson.DayDateTime(Recurrence.Format(next));
        task["DueDate"] = Recurrence.Format(next);
        foreach (var s in ((JsonArray)task["Subtasks"]!).OfType<JsonObject>())
        {
            s["IsCompleted"] = false;
            s["CompletedDateTime"] = null;
        }

        // The app switches the reminder off when completing; the next occurrence gets it back, moved along.
        if (before["ReminderDateTime"] is JsonObject reminder && SyncJson.Str(reminder["DateTime"]) is { } r &&
            DateTime.TryParse(r, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
        {
            var moved = (JsonObject)reminder.DeepClone();
            moved["DateTime"] = at.AddDays(next.DayNumber - due.DayNumber)
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + (r.EndsWith('Z') ? "Z" : "");
            task["ReminderDateTime"] = moved;
            task["IsReminderOn"] = before["IsReminderOn"]?.DeepClone();
        }
        return (copyItem, copy);
    }

    // ------------------------------------------------------------------ subtasks (steps)

    private JsonObject NewSubtask(JsonObject request, string now)
    {
        var step = SyncJson.NewSubtask(Guid.NewGuid().ToString(), now);
        SyncJson.Merge(step, request, SubtaskOwned);
        step["CompletedDateTime"] = SyncJson.Bool(step["IsCompleted"]) ? now : null;
        return step;
    }

    private async Task<(SyncItem Item, JsonObject Task, JsonArray Steps)> LoadTaskAsync(SyncContext ctx, string taskId)
    {
        var item = await FindAsync(ctx, ItemKind.Task, taskId);
        var task = SyncJson.Parse(item.Json);
        if (task["Subtasks"] is not JsonArray steps)
            task["Subtasks"] = steps = new JsonArray();
        return (item, task, steps);
    }

    private async Task SaveTaskAsync(SyncContext ctx, SyncItem item, JsonObject task)
    {
        // A step change bumps the parent task into the next delta (as the service does).
        Touch(task);
        Save(item, task);
        Notify(ctx, item.ItemId, "Updated", TypeTask, task);
        await ShareTaskAsync(ctx, item, task);
    }

    public Task<JsonArray> ListSubtasksAsync(SyncContext ctx, string taskId) =>
        WriteAsync(ctx, async () => (JsonArray)(await LoadTaskAsync(ctx, taskId)).Steps.DeepClone());

    public Task<JsonObject> CreateSubtaskAsync(SyncContext ctx, string taskId, JsonObject? body) =>
        WriteAsync(ctx, async () =>
        {
            var (item, task, steps) = await LoadTaskAsync(ctx, taskId);
            var step = NewSubtask(Body(body), Now());
            steps.Add(step);
            await SaveTaskAsync(ctx, item, task);
            return (JsonObject)step.DeepClone();
        });

    public Task<JsonObject> PatchSubtaskAsync(SyncContext ctx, string taskId, string id, JsonObject? body) =>
        WriteAsync(ctx, async () =>
        {
            var (item, task, steps) = await LoadTaskAsync(ctx, taskId);
            var step = steps.OfType<JsonObject>().FirstOrDefault(s => SyncJson.Str(s["Id"]) == id)
                       ?? throw SyncException.ItemNotFound();
            bool wasCompleted = SyncJson.Bool(step["IsCompleted"]);
            SyncJson.Merge(step, Body(body), SubtaskOwned);
            bool isCompleted = SyncJson.Bool(step["IsCompleted"]);
            if (isCompleted && !wasCompleted)
                step["CompletedDateTime"] = Now();
            else if (!isCompleted)
                step["CompletedDateTime"] = null;
            await SaveTaskAsync(ctx, item, task);
            return (JsonObject)step.DeepClone();
        });

    public Task<bool> DeleteSubtaskAsync(SyncContext ctx, string taskId, string id) =>
        WriteAsync(ctx, async () =>
        {
            var (item, task, steps) = await LoadTaskAsync(ctx, taskId);
            var step = steps.OfType<JsonObject>().FirstOrDefault(s => SyncJson.Str(s["Id"]) == id)
                       ?? throw SyncException.ItemNotFound();
            steps.Remove(step);
            await SaveTaskAsync(ctx, item, task);
            return true;
        });

    // ------------------------------------------------------------------ assignments (shared lists)

    /// <summary>POST tasks/{id}/assignments {"OrderDateTime","Assignee":{"Id"}}: kept in the task's
    /// "Assignments" array, same Id in every member's copy.</summary>
    public Task<JsonObject> CreateAssignmentAsync(SyncContext ctx, string taskId, JsonObject? body) =>
        WriteAsync(ctx, async () =>
        {
            var request = Body(body);
            var assignee = SyncJson.Str(request["Assignee"]?["Id"]) ?? throw SyncException.BadRequest("Assignee.Id required");
            var (item, task, _) = await LoadTaskAsync(ctx, taskId);
            if (task["Assignments"] is not JsonArray list)
                task["Assignments"] = list = new JsonArray();
            var assignment = new JsonObject
            {
                ["Id"] = Guid.NewGuid().ToString(),
                ["Assigner"] = SyncJson.UserRef(ctx.UserId),
                ["Assignee"] = SyncJson.UserRef(assignee),
                ["AssignedDateTime"] = Now(),
                ["OrderDateTime"] = request["OrderDateTime"]?.DeepClone(),
            };
            list.Add(assignment);
            await SaveTaskAsync(ctx, item, task);
            return (JsonObject)assignment.DeepClone();
        });

    public Task<bool> DeleteAssignmentAsync(SyncContext ctx, string taskId, string id) =>
        WriteAsync(ctx, async () =>
        {
            var (item, task, _) = await LoadTaskAsync(ctx, taskId);
            var assignment = (task["Assignments"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(a => SyncJson.Str(a["Id"]) == id) ?? throw SyncException.ItemNotFound();
            ((JsonArray)task["Assignments"]!).Remove(assignment);
            await SaveTaskAsync(ctx, item, task);
            return true;
        });

    // ------------------------------------------------------------------ settings

    public async Task<JsonArray> ListSettingsAsync(SyncContext ctx)
    {
        var stored = await db.Settings.AsNoTracking().Where(s => s.UserPk == ctx.UserPk).ToListAsync();
        var value = new JsonArray();
        if (stored.All(s => s.Key != "PhysicalEnvironment"))
            value.Add(Setting("PhysicalEnvironment", "Prod"));
        foreach (var s in stored.OrderBy(s => s.Key, StringComparer.Ordinal))
            value.Add(Setting(s.Key, s.Value));
        return value;
    }

    public Task<JsonObject> SetSettingAsync(SyncContext ctx, string key, JsonObject? body) =>
        WriteAsync(ctx, async () =>
        {
            var value = Body(body)["Value"] switch
            {
                JsonValue v when v.TryGetValue<string>(out var s) => s,
                null => "",
                var other => other.ToJsonString(),
            };
            var setting = await db.Settings.SingleOrDefaultAsync(s => s.UserPk == ctx.UserPk && s.Key == key);
            if (setting is null)
                db.Settings.Add(new UserSetting { UserPk = ctx.UserPk, Key = key, Value = value });
            else
                setting.Value = value;
            var result = Setting(key, value);
            Notify(ctx, key, "Updated", TypeSetting, result);
            return result;
        });

    private static JsonObject Setting(string key, string value) => new() { ["Key"] = key, ["Value"] = value };
}
