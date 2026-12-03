namespace TodoServer.Data;

public sealed class User
{
    public int Id { get; set; }

    /// <summary>Public account id (16 uppercase hex chars like an MSA CID). Sent to the app as user_id.</summary>
    public required string UserId { get; set; }

    /// <summary>Login name, normalised to lowercase. Shown in the app as the account email.</summary>
    public required string Username { get; set; }

    public required string PasswordHash { get; set; }
    public string GivenName { get; set; } = "";
    public string LastName { get; set; } = "";

    public int FailedLogins { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>Last change sequence number handed out for this user's sync data (= newest delta token).</summary>
    public long ChangeSeq { get; set; }
}

public enum ItemKind
{
    Folder = 1,
    Task = 2,
    Group = 3,
}

/// <summary>
/// A list (TaskFolder), task or folder group, stored as the JSON object the app sees.
/// Steps (subtasks) live inside their task's JSON, as the app receives them.
/// </summary>
public sealed class SyncItem
{
    public int Pk { get; set; }
    public int UserPk { get; set; }
    public ItemKind Kind { get; set; }
    public required string ItemId { get; set; }

    /// <summary>Tasks only: the list they are in (delta scope).</summary>
    public string? FolderId { get; set; }

    /// <summary>Change sequence of the last write; in a delta when greater than the token.</summary>
    public long Seq { get; set; }

    public required string Json { get; set; }

    /// <summary>Tasks in a shared list: the same value on every member's copy of the task (each copy has its
    /// own Id, as at Microsoft). Null for tasks in unshared lists.</summary>
    public string? ShareKey { get; set; }
}

/// <summary>A shared list: the owner's list plus the invitation link. Each member has their own copy of the
/// list (<see cref="SharedFolderMember.FolderId"/>) and of its tasks (same <see cref="SyncItem.ShareKey"/>).</summary>
public sealed class SharedFolder
{
    public int Pk { get; set; }
    public int OwnerUserPk { get; set; }

    /// <summary>Current invitation token (in the link). A new one each time access is opened again.</summary>
    public required string Token { get; set; }

    /// <summary>False = "limit access to current members" (SharingStatus Closed): the link doesn't work.</summary>
    public bool IsOpen { get; set; }

    public DateTime CreatedUtc { get; set; }
}

public sealed class SharedFolderMember
{
    public int SharedFolderPk { get; set; }
    public int UserPk { get; set; }

    /// <summary>The member's own copy of the list (the owner's list for the owner).</summary>
    public required string FolderId { get; set; }

    public bool IsOwner { get; set; }
    public DateTime JoinedUtc { get; set; }
}

/// <summary>A deletion (or a task moving out of a list), reported in deltas as {"Id":..,"Reason":"deleted"}.</summary>
public sealed class Tombstone
{
    public int Pk { get; set; }
    public int UserPk { get; set; }
    public ItemKind Kind { get; set; }
    public required string ItemId { get; set; }
    public string? FolderId { get; set; }
    public long Seq { get; set; }
}

/// <summary>Server-wide values, e.g. "DatabaseId" (part of every delta token; a restored backup has another one).</summary>
public sealed class ServerInfo
{
    public const string DatabaseIdKey = "DatabaseId";

    public required string Key { get; set; }
    public required string Value { get; set; }
}

public sealed class UserSetting
{
    public int UserPk { get; set; }
    public required string Key { get; set; }
    public required string Value { get; set; }
}

public sealed class AuthCode
{
    /// <summary>SHA-256 (hex) of the code; the code itself is never stored.</summary>
    public required string CodeHash { get; set; }
    public int UserPk { get; set; }
    public User? User { get; set; }
    public required string ClientId { get; set; }
    public required string RedirectUri { get; set; }
    public DateTime ExpiresUtc { get; set; }
}

public enum TokenKind
{
    Access = 1,
    Refresh = 2,
}

public sealed class Token
{
    public int Id { get; set; }

    /// <summary>SHA-256 (hex) of the token; the token itself is never stored.</summary>
    public required string TokenHash { get; set; }
    public TokenKind Kind { get; set; }
    public int UserPk { get; set; }
    public User? User { get; set; }

    /// <summary>Refresh token that issued this access token (null for refresh tokens).</summary>
    public int? ParentId { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? LastUsedUtc { get; set; }
}
