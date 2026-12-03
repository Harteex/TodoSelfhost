using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TodoServer.Data;

namespace TodoServer.Sync;

/// <summary>
/// Shared lists, as Microsoft does them (docs/protocol.md "Shared lists"): every member has their own copy of
/// the list and of its tasks, with their own Ids. The copies of one task share a <see cref="SyncItem.ShareKey"/>.
/// A write to a task in a shared list is copied to the other members' copies, except the per-member fields
/// (My Day, reminder). Name and theme of the list belong to the owner; position, sorting, group and grocery
/// settings are each member's own. Removing a member, or a member leaving, deletes their copy at once.
/// </summary>
public sealed partial class SyncStore
{
    public const string TypeMember = "TaskFolderMember";

    /// <summary>List fields the owner sets for everyone.</summary>
    private static readonly string[] SharedFolderFields = ["Name", "ThemeColor", "ThemeBackground"];

    /// <summary>Task fields each member keeps for themselves (and their defaults on a new copy).</summary>
    private static readonly (string Key, Func<JsonNode?> Default)[] PerMemberTaskFields =
    [
        ("CommittedDay", () => null),
        ("CommittedOrder", () => null),
        ("PostponedDay", () => null),
        ("IsReminderOn", () => false),
        ("ReminderDateTime", () => null),
    ];

    private readonly record struct Share(SharedFolder Folder, SharedFolderMember Me, List<SharedFolderMember> Members);

    private static SyncException InvitationNotFound() =>
        new(StatusCodes.Status404NotFound, "itemNotFound", "Item not found");

    private static string SharingLink(SyncContext ctx, string token) => $"{ctx.Origin}/sharing?InvitationToken={token}";

    public static string DisplayName(User u) =>
        $"{u.GivenName} {u.LastName}".Trim() is { Length: > 0 } n ? n : u.Username;

    /// <summary>The share a user's list belongs to (the user's own copy), or null for an unshared list.</summary>
    private async Task<Share?> ShareOfFolderAsync(int userPk, string? folderId)
    {
        if (folderId is null)
            return null;
        var me = await db.SharedFolderMembers.SingleOrDefaultAsync(m => m.UserPk == userPk && m.FolderId == folderId);
        if (me is null)
            return null;
        var folder = await db.SharedFolders.SingleAsync(s => s.Pk == me.SharedFolderPk);
        var members = await db.SharedFolderMembers.Where(m => m.SharedFolderPk == folder.Pk).ToListAsync();
        return new Share(folder, me, members);
    }

    private async Task<Share> ShareOfTokenAsync(string? token, bool mustBeOpen)
    {
        var folder = await db.SharedFolders.SingleOrDefaultAsync(s => s.Token == token);
        if (folder is null || (mustBeOpen && !folder.IsOpen))
            throw InvitationNotFound();
        var members = await db.SharedFolderMembers.Where(m => m.SharedFolderPk == folder.Pk).ToListAsync();
        return new Share(folder, members.Single(m => m.IsOwner), members);
    }

    private JsonObject MemberJson(User u, bool isOwner, string recipientFolderId, SyncContext ctx) => new()
    {
        ["AvatarUrl"] = $"{ctx.Origin}/avatar/{u.UserId}",
        ["DisplayName"] = DisplayName(u),
        ["Id"] = u.UserId,
        ["IsOwner"] = isOwner,
        ["TaskFolderId"] = recipientFolderId,
        ["Status"] = "Succeeded",
    };

    private async Task<SyncItem> FolderItemAsync(int userPk, string folderId) =>
        await db.Items.SingleAsync(i => i.UserPk == userPk && i.Kind == ItemKind.Folder && i.ItemId == folderId);

    // ------------------------------------------------------------------ invitations

    /// <summary>POST invitations {"TaskFolderId"}: shares the list (or returns it if it already is). Answers with
    /// the whole list, now with IsSharedFolder, SharingStatus "Open" and the SharingLink.</summary>
    public Task<JsonObject> CreateInvitationAsync(SyncContext ctx, JsonObject? body) =>
        WriteAsync(ctx, async () =>
        {
            var folderId = SyncJson.Str(Body(body)["TaskFolderId"]);
            var item = await FindAsync(ctx, ItemKind.Folder, folderId ?? "", SyncException.FolderNotFound);
            var folder = SyncJson.Parse(item.Json);
            if (await ShareOfFolderAsync(ctx.UserPk, folderId) is not null)
                return folder;
            if (SyncJson.Bool(folder["IsDefaultFolder"]))
                throw SyncException.BadRequest("The default list can't be shared.");

            var share = new SharedFolder
            {
                OwnerUserPk = ctx.UserPk,
                Token = SyncJson.NewToken(),
                IsOpen = true,
                CreatedUtc = time.GetUtcNow().UtcDateTime,
            };
            db.SharedFolders.Add(share);
            await db.SaveChangesAsync();
            db.SharedFolderMembers.Add(new SharedFolderMember
            {
                SharedFolderPk = share.Pk, UserPk = ctx.UserPk, FolderId = item.ItemId, IsOwner = true, JoinedUtc = share.CreatedUtc,
            });
            foreach (var task in await db.Items.Where(i => i.UserPk == ctx.UserPk && i.Kind == ItemKind.Task && i.FolderId == item.ItemId).ToListAsync())
                task.ShareKey = SyncJson.NewId();

            folder["IsSharedFolder"] = true;
            folder["SharingStatus"] = "Open";
            folder["SharingLink"] = SharingLink(ctx, share.Token);
            folder["ChangeKey"] = SyncJson.NewChangeKey();
            Save(item, folder);
            Notify(ctx, item.ItemId, "Updated", TypeFolder, folder);
            return folder;
        });

    /// <summary>GET invitations/{token}: what the app shows before joining. 404 itemNotFound when the link
    /// doesn't work (unknown, access limited, sharing stopped).</summary>
    public Task<JsonObject> InvitationInfoAsync(SyncContext ctx, string token) =>
        WriteAsync(ctx, async () =>
        {
            var share = await ShareOfTokenAsync(token, mustBeOpen: true);
            var owner = await db.Users.SingleAsync(u => u.Id == share.Folder.OwnerUserPk);
            var folder = SyncJson.Parse((await FolderItemAsync(owner.Id, share.Me.FolderId)).Json);
            return new JsonObject
            {
                ["FolderDisplayName"] = SyncJson.Str(folder["Name"]),
                ["OwnerDisplayName"] = DisplayName(owner),
                ["OwnerAvatarUrl"] = $"{ctx.Origin}/avatar/{owner.UserId}",
                ["IsCrossTenant"] = false,
            };
        });

    /// <summary>POST invitations/accept {"InvitationToken","OrderDateTime"}: the caller gets their own copy of
    /// the list and its tasks (new Ids). Already a member (or the owner): their existing list.</summary>
    public Task<JsonObject> AcceptInvitationAsync(SyncContext ctx, JsonObject? body) =>
        WriteAsync(ctx, async () =>
        {
            var request = Body(body);
            var share = await ShareOfTokenAsync(SyncJson.Str(request["InvitationToken"]), mustBeOpen: true);
            if (share.Members.FirstOrDefault(m => m.UserPk == ctx.UserPk) is { } existing)
                return SyncJson.Parse((await FolderItemAsync(ctx.UserPk, existing.FolderId)).Json);

            var ownerFolder = SyncJson.Parse((await FolderItemAsync(share.Folder.OwnerUserPk, share.Me.FolderId)).Json);
            var id = SyncJson.NewId();
            var folder = SyncJson.NewFolder(id, "", isDefault: false);
            foreach (var key in SharedFolderFields)
                folder[key] = ownerFolder[key]?.DeepClone();
            folder["IsSharedFolder"] = true;
            folder["IsOwner"] = false;
            folder["SharingStatus"] = ownerFolder["SharingStatus"]?.DeepClone();
            folder["SharingLink"] = ownerFolder["SharingLink"]?.DeepClone();
            folder["OrderDateTime"] = request["OrderDateTime"]?.DeepClone();
            Insert(ctx.UserPk, ItemKind.Folder, id, null, folder);

            var member = new SharedFolderMember
            {
                SharedFolderPk = share.Folder.Pk, UserPk = ctx.UserPk, FolderId = id, JoinedUtc = time.GetUtcNow().UtcDateTime,
            };
            db.SharedFolderMembers.Add(member);

            var tasks = await db.Items.Where(i => i.UserPk == share.Folder.OwnerUserPk && i.Kind == ItemKind.Task &&
                                                  i.FolderId == share.Me.FolderId).ToListAsync();
            foreach (var source in tasks)
            {
                source.ShareKey ??= SyncJson.NewId();
                var taskId = SyncJson.NewId();
                Insert(ctx.UserPk, ItemKind.Task, taskId, id, SharedTaskCopy(SyncJson.Parse(source.Json), null, taskId, id), source.ShareKey);
            }
            Notify(ctx, id, "Created", TypeFolder, folder);

            var me = _user!;
            foreach (var other in share.Members)
                Notify(other.UserPk, ctx, me.UserId, "Created", TypeMember, MemberJson(me, false, other.FolderId, ctx));
            return folder;
        });

    /// <summary>DELETE invitations/{token} ("Stop sharing", owner): every member loses the list, the owner's list
    /// is an ordinary list again.</summary>
    public Task<bool> StopSharingAsync(SyncContext ctx, string token) =>
        WriteAsync(ctx, async () =>
        {
            var share = await ShareOfTokenAsync(token, mustBeOpen: false);
            if (share.Folder.OwnerUserPk != ctx.UserPk)
                throw InvitationNotFound();
            await UnshareAsync(ctx, share);
            var item = await FolderItemAsync(ctx.UserPk, share.Me.FolderId);
            var folder = SyncJson.Parse(item.Json);
            folder["IsSharedFolder"] = false;
            folder["SharingStatus"] = "NotShared";
            folder["SharingLink"] = null;
            folder["ChangeKey"] = SyncJson.NewChangeKey();
            Save(item, folder);
            Notify(ctx, item.ItemId, "Updated", TypeFolder, folder);
            return true;
        });

    // ------------------------------------------------------------------ members

    /// <summary>The members as the caller sees them (TaskFolderId = the caller's copy). Empty when not shared.</summary>
    public Task<JsonArray> MembersAsync(SyncContext ctx, string folderId) =>
        WriteAsync(ctx, async () =>
        {
            await RequireFolderAsync(ctx, folderId);
            var list = new JsonArray();
            if (await ShareOfFolderAsync(ctx.UserPk, folderId) is not { } share)
                return list;
            var pks = share.Members.Select(m => m.UserPk).ToList();
            var users = await db.Users.AsNoTracking().Where(u => pks.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
            foreach (var m in share.Members.OrderByDescending(m => m.IsOwner).ThenBy(m => m.JoinedUtc))
                list.Add(MemberJson(users[m.UserPk], m.IsOwner, folderId, ctx));
            return list;
        });

    /// <summary>DELETE taskfolders/{id}/members/{userId}: the owner removes a member.</summary>
    public Task<bool> RemoveMemberAsync(SyncContext ctx, string folderId, string userId) =>
        WriteAsync(ctx, async () =>
        {
            await RequireFolderAsync(ctx, folderId);
            var share = await ShareOfFolderAsync(ctx.UserPk, folderId) ?? throw SyncException.ItemNotFound();
            if (!share.Me.IsOwner)
                throw new SyncException(StatusCodes.Status403Forbidden, "AccessDenied", "Only the owner can remove members.");
            var user = await db.Users.SingleOrDefaultAsync(u => u.UserId == userId) ?? throw SyncException.ItemNotFound();
            var member = share.Members.FirstOrDefault(m => m.UserPk == user.Id && !m.IsOwner) ?? throw SyncException.ItemNotFound();
            await RemoveMemberAsync(ctx, share, member);
            return true;
        });

    /// <summary>Deletes the member's copy (list + tasks, tombstone for the list) and tells everyone.</summary>
    private async Task RemoveMemberAsync(SyncContext ctx, Share share, SharedFolderMember member)
    {
        var folder = await db.Items.SingleOrDefaultAsync(i => i.UserPk == member.UserPk && i.Kind == ItemKind.Folder && i.ItemId == member.FolderId);
        if (folder is not null)
        {
            DeleteFolderItem(member.UserPk, folder);
            Notify(member.UserPk, ctx, member.FolderId, "Deleted", TypeFolder, null);
        }
        db.SharedFolderMembers.Remove(member);
        share.Members.Remove(member);
        var user = await db.Users.SingleAsync(u => u.Id == member.UserPk);
        foreach (var other in share.Members)
            Notify(other.UserPk, ctx, user.UserId, "Deleted", TypeMember, MemberJson(user, false, other.FolderId, ctx));
    }

    /// <summary>Ends a share: all members but the owner lose their copy; the owner's tasks are no longer linked.</summary>
    private async Task UnshareAsync(SyncContext ctx, Share share)
    {
        foreach (var member in share.Members.Where(m => !m.IsOwner).ToList())
            await RemoveMemberAsync(ctx, share, member);
        db.SharedFolderMembers.RemoveRange(share.Members);
        db.SharedFolders.Remove(share.Folder);
        foreach (var task in await db.Items.Where(i => i.UserPk == share.Me.UserPk && i.Kind == ItemKind.Task && i.FolderId == share.Me.FolderId).ToListAsync())
            task.ShareKey = null;
    }

    // ------------------------------------------------------------------ list changes by the owner

    /// <summary>"Limit access to current members": SharingStatus Closed makes the link stop working; Open again
    /// makes a new link (as at Microsoft).</summary>
    private void ApplySharingStatus(SyncContext ctx, SharedFolder share, JsonObject folder, JsonObject request)
    {
        switch (SyncJson.Str(request["SharingStatus"]))
        {
            case "Closed":
                share.IsOpen = false;
                break;
            case "Open" when !share.IsOpen:
                share.IsOpen = true;
                share.Token = SyncJson.NewToken();
                break;
        }
        folder["SharingStatus"] = share.IsOpen ? "Open" : "Closed";
        folder["SharingLink"] = SharingLink(ctx, share.Token);
    }

    /// <summary>Copies the owner's name, theme and sharing state to the members' copies (only what changed).</summary>
    private async Task CopySharedFolderFieldsAsync(SyncContext ctx, Share share, JsonObject ownerFolder)
    {
        foreach (var member in share.Members.Where(m => !m.IsOwner))
        {
            var item = await FolderItemAsync(member.UserPk, member.FolderId);
            var folder = SyncJson.Parse(item.Json);
            bool changed = false;
            foreach (var key in SharedFolderFields.Append("SharingStatus").Append("SharingLink"))
            {
                if (JsonNode.DeepEquals(folder[key], ownerFolder[key]))
                    continue;
                folder[key] = ownerFolder[key]?.DeepClone();
                changed = true;
            }
            if (!changed)
                continue;
            folder["ChangeKey"] = SyncJson.NewChangeKey();
            Save(item, folder);
            Notify(member.UserPk, ctx, item.ItemId, "Updated", TypeFolder, folder);
        }
    }

    // ------------------------------------------------------------------ tasks in shared lists

    /// <summary>After a write to a task: if it is in a shared list, create or update every other member's copy.</summary>
    private async Task ShareTaskAsync(SyncContext ctx, SyncItem item, JsonObject task)
    {
        if (await ShareOfFolderAsync(item.UserPk, item.FolderId) is not { } share)
            return;
        await db.SaveChangesAsync(); // copies added earlier in this request must show up in the query below
        item.ShareKey ??= SyncJson.NewId();
        var key = item.ShareKey;
        var copies = await db.Items.Where(i => i.ShareKey == key && i.Kind == ItemKind.Task && i.UserPk != item.UserPk).ToListAsync();
        foreach (var member in share.Members.Where(m => m.UserPk != item.UserPk))
        {
            var existing = copies.FirstOrDefault(c => c.UserPk == member.UserPk);
            if (existing is null)
            {
                var id = SyncJson.NewId();
                var copy = SharedTaskCopy(task, null, id, member.FolderId);
                Insert(member.UserPk, ItemKind.Task, id, member.FolderId, copy, key);
                Notify(member.UserPk, ctx, id, "Created", TypeTask, copy);
            }
            else
            {
                var copy = SharedTaskCopy(task, SyncJson.Parse(existing.Json), existing.ItemId, member.FolderId);
                Save(existing, copy);
                Notify(member.UserPk, ctx, existing.ItemId, "Updated", TypeTask, copy);
            }
        }
    }

    /// <summary>A task deleted or moved out of a shared list: the other members' copies are deleted.</summary>
    private async Task UnshareTaskAsync(SyncContext ctx, SyncItem item)
    {
        if (item.ShareKey is not { } key)
            return;
        await db.SaveChangesAsync();
        var copies = await db.Items.Where(i => i.ShareKey == key && i.Kind == ItemKind.Task && i.UserPk != item.UserPk).ToListAsync();
        foreach (var copy in copies)
        {
            db.Items.Remove(copy);
            Bury(copy.UserPk, ItemKind.Task, copy.ItemId, copy.FolderId);
            Notify(copy.UserPk, ctx, copy.ItemId, "Deleted", TypeTask, null);
        }
        item.ShareKey = null;
    }

    /// <summary>The task as another member stores it: shared fields from <paramref name="source"/>, but their own
    /// Id, list, ChangeKey, creation time and per-member fields (from <paramref name="existing"/>, or defaults).</summary>
    private static JsonObject SharedTaskCopy(JsonObject source, JsonObject? existing, string id, string folderId)
    {
        var copy = (JsonObject)source.DeepClone();
        copy["Id"] = id;
        copy["ParentFolderId"] = folderId;
        copy["ChangeKey"] = SyncJson.NewChangeKey();
        if (existing?["CreatedDateTime"] is { } created)
            copy["CreatedDateTime"] = created.DeepClone();
        foreach (var (key, defaultValue) in PerMemberTaskFields)
            copy[key] = existing is null ? defaultValue() : existing[key]?.DeepClone();
        return copy;
    }
}
