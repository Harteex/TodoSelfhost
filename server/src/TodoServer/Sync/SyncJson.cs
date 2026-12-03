using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TodoServer.Sync;

/// <summary>
/// Object shapes and normalisations of the To Do sync API (docs/protocol.md). Defaults are copied
/// from the objects the real service returned.
/// </summary>
internal static partial class SyncJson
{
    public static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    public static string Timestamp(DateTimeOffset t) =>
        t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary>Opaque id, URL-safe (used in paths like /tasks/{id}).</summary>
    public static string NewId() => Base64Url(RandomNumberGenerator.GetBytes(18));

    /// <summary>Invitation token for a sharing link (256 bits, URL-safe).</summary>
    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string NewChangeKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(12));

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    public static string Serialize(JsonNode node) => node.ToJsonString(Options);

    public static JsonObject NewFolder(string id, string name, bool isDefault) => new()
    {
        ["ChangeKey"] = NewChangeKey(),
        ["Id"] = id,
        ["IsDefaultFolder"] = isDefault,
        ["IsSharedFolder"] = false,
        ["IsOwner"] = true,
        ["Name"] = name,
        ["CreatedWithLocalId"] = "",
        ["OrderDateTime"] = null,
        ["SharingLink"] = null,
        ["ShowCompletedTasks"] = true,
        ["SortAscending"] = isDefault,
        ["SortType"] = 0,
        ["ThemeBackground"] = "mountain",
        ["ThemeColor"] = "blue",
        ["ExcludeFromSuggestions"] = false,
        ["FolderType"] = null,
        ["SyncStatus"] = "Synced",
        ["SharingStatus"] = "NotShared",
        ["ParentFolderGroupId"] = null,
        ["AllExtensions"] = new JsonObject
        {
            ["Com_Microsoft_Grocery_Configs"] = new JsonObject
            {
                ["BannerCounter@odata.type"] = "#Int64",
                ["BannerCounter"] = 0,
                ["IsGrocery"] = false,
                ["AutoSuggestSetting"] = "DISABLED",
            },
        },
    };

    public static JsonObject NewTask(string id, string folderId, string userId, string? requestId, string now) => new()
    {
        ["Body"] = new JsonObject { ["Content"] = "", ["ContentType"] = "HTML" },
        ["BodyLastModifiedTime"] = null,
        ["DueDate"] = null,
        ["StartDateTime"] = null,
        ["ChangeKey"] = NewChangeKey(),
        ["CommittedDay"] = null,
        ["CommittedOrder"] = null,
        ["CompletedDateTime"] = null,
        ["CreatedDateTime"] = now,
        ["CreatedWithLocalId"] = "",
        ["DueDateTime"] = null,
        ["Id"] = id,
        ["UncommittedDue"] = false,
        ["IsIgnored"] = false,
        ["IsImported"] = false,
        ["IsReminderOn"] = false,
        ["LastModifiedDateTime"] = now,
        ["OrderDateTime"] = null,
        ["ParentFolderId"] = folderId,
        ["PostponedDay"] = null,
        ["Recurrence"] = null,
        ["ReminderDateTime"] = null,
        ["Status"] = "NotStarted",
        ["Subject"] = "",
        ["Source"] = null,
        ["CreatedByRequestId"] = requestId,
        ["Subtasks"] = new JsonArray(),
        ["Assignments"] = new JsonArray(),
        ["LinkedEntities"] = new JsonArray(),
        ["AllExtensions"] = null,
        ["Importance"] = "Normal",
        ["CreatedByUser"] = UserRef(userId),
        ["CompletedByUser"] = null,
        ["Categories"] = new JsonArray(),
        ["Sensitivity"] = "Normal",
    };

    public static JsonObject NewSubtask(string id, string now) => new()
    {
        ["CompletedDateTime"] = null,
        ["CreatedDateTime"] = now,
        ["Id"] = id,
        ["OrderDateTime"] = null,
        ["IsCompleted"] = false,
        ["Subject"] = "",
        ["ExternalId"] = null,
    };

    public static JsonObject NewGroup(string id) => new()
    {
        ["Id"] = id,
        ["OrderDateTime"] = null,
        ["Name"] = "",
    };

    public static JsonObject UserRef(string userId) => new()
    {
        ["Id"] = userId,
        ["PrincipalName"] = null,
        ["DisplayName"] = null,
        ["SmtpAddress"] = null,
    };

    public static JsonObject Deleted(string id) => new() { ["Id"] = id, ["Reason"] = "deleted" };

    /// <summary>Copies the request's fields over <paramref name="target"/>, except the server-owned ones.</summary>
    public static void Merge(JsonObject target, JsonObject patch, IReadOnlySet<string> serverOwned)
    {
        foreach (var (key, value) in patch)
        {
            if (serverOwned.Contains(key))
                continue;
            if (key == "AllExtensions" && value is JsonObject ext && target[key] is JsonObject existing)
            {
                // The app patches one extension at a time, without the "@odata.type" annotations
                // the service added: merge per extension, field by field.
                foreach (var (ek, ev) in ext)
                {
                    if (ev is JsonObject fields && existing[ek] is JsonObject current)
                    {
                        foreach (var (fk, fv) in fields)
                            current[fk] = fv?.DeepClone();
                    }
                    else
                    {
                        existing[ek] = ev?.DeepClone();
                    }
                }
                continue;
            }
            target[key] = value?.DeepClone();
        }
    }

    // ---- Normalisations the real service applied (docs/protocol.md "Server normalisations") ----

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2})")]
    private static partial Regex DatePrefix();

    /// <summary>"2026-12-06" or any datetime → "2026-12-06", or null.</summary>
    public static string? DatePart(JsonNode? dateTimeTimeZone)
    {
        var s = dateTimeTimeZone switch
        {
            JsonObject o => o["DateTime"]?.GetValue<string>(),
            JsonValue v when v.TryGetValue<string>(out var str) => str,
            _ => null,
        };
        if (s is null)
            return null;
        var m = DatePrefix().Match(s);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>A day as the service returns it in a DateTimeTimeZone: midnight UTC of that date.</summary>
    public static JsonObject DayDateTime(string date) => new()
    {
        ["DateTime"] = date + "T00:00:00.0000000",
        ["TimeZone"] = "UTC",
    };

    public static void NormalizeTask(JsonObject task)
    {
        // Due and completed dates are whole days: the app sends {"DateTime":"2026-12-06","TimeZone":"Europe/Berlin"},
        // the service answers {"DateTime":"2026-12-06T00:00:00.0000000","TimeZone":"UTC"} (+ "DueDate":"2026-12-06").
        var due = DatePart(task["DueDateTime"]);
        task["DueDateTime"] = due is null ? null : DayDateTime(due);
        task["DueDate"] = due;

        var completed = DatePart(task["CompletedDateTime"]);
        task["CompletedDateTime"] = completed is null ? null : DayDateTime(completed);

        // My Day: "2026-11-29" → "2026-11-29T00:00:00Z".
        foreach (var key in new[] { "CommittedDay", "PostponedDay" })
        {
            if (task[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length == 10)
                task[key] = s + "T00:00:00Z";
        }

        if (task["Recurrence"] is JsonObject rec && rec["CompletingWillTriggerAnotherRecurrence"] is null)
            rec["CompletingWillTriggerAnotherRecurrence"] = true;

        if (task["Body"] is JsonObject body && body["Content"] is null)
            body["Content"] = "";

        if (task["Subtasks"] is not JsonArray)
            task["Subtasks"] = new JsonArray();
    }

    public static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}
