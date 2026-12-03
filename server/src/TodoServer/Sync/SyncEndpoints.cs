using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using TodoServer.Auth;
using TodoServer.Data;

namespace TodoServer.Sync;

/// <summary>
/// The To Do sync API the app calls under its base URL (patched to https://host/todob2/api/v1/).
/// Shapes and behaviour: docs/protocol.md.
/// </summary>
public static class SyncEndpoints
{
    public const string BasePath = "/todob2/api/v1";

    public static void MapSyncEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup(BasePath).RequireAuthorization().AddEndpointFilter(async (ctx, next) =>
        {
            try
            {
                return await next(ctx);
            }
            catch (SyncException e)
            {
                return Error(e.Status, e.Code, e.Message);
            }
        });

        // ---- lists
        api.MapGet("/taskfolders", async (HttpContext http, SyncStore store) =>
        {
            var token = http.Request.Query["deltatoken"].FirstOrDefault();
            var r = await store.DeltaAsync(Ctx(http), ItemKind.Folder, null, token);
            return Delta(r, $"{Base(http)}taskfolders?deltatoken={r.Token}&maxPageSize=50" +
                            "&$select=*,AllExtensions/Com_Wunderlist_Import,AllExtensions/Com_Microsoft_Grocery_Configs");
        });
        api.MapPost("/taskfolders", async (HttpContext http, SyncStore store) =>
            Json(await store.CreateFolderAsync(Ctx(http), await BodyAsync(http)), StatusCodes.Status201Created));
        api.MapGet("/taskfolders/{id}", async (HttpContext http, SyncStore store, string id) =>
            Json(await store.GetAsync(Ctx(http), ItemKind.Folder, id)));
        api.MapPatch("/taskfolders/{id}", async (HttpContext http, SyncStore store, string id) =>
            Json(await store.PatchFolderAsync(Ctx(http), id, await BodyAsync(http))));
        api.MapDelete("/taskfolders/{id}", async (HttpContext http, SyncStore store, string id) =>
        {
            await store.DeleteFolderAsync(Ctx(http), id);
            return Results.NoContent();
        });

        // ---- tasks
        api.MapGet("/tasks", async (HttpContext http, SyncStore store) =>
        {
            var folderId = http.Request.Query["parentFolderId"].FirstOrDefault();
            var token = http.Request.Query["deltatoken"].FirstOrDefault();
            var r = await store.DeltaAsync(Ctx(http), ItemKind.Task, folderId, token);
            return Delta(r, $"{Base(http)}tasks?deltatoken={r.Token}&maxPageSize=50" +
                            $"&parentFolderId={Uri.EscapeDataString(folderId ?? "")}&$expand=LinkedEntities");
        });
        api.MapPost("/taskfolders/{folderId}/tasks", async (HttpContext http, SyncStore store, string folderId) =>
            Json(await store.CreateTaskAsync(Ctx(http), folderId, await BodyAsync(http)), StatusCodes.Status201Created));
        api.MapPost("/tasks", async (HttpContext http, SyncStore store) =>
            Json(await store.CreateTaskAsync(Ctx(http), null, await BodyAsync(http)), StatusCodes.Status201Created));
        api.MapGet("/tasks/{id}", async (HttpContext http, SyncStore store, string id) =>
            Json(await store.GetAsync(Ctx(http), ItemKind.Task, id)));
        api.MapPatch("/tasks/{id}", async (HttpContext http, SyncStore store, string id) =>
            Json(await store.PatchTaskAsync(Ctx(http), id, await BodyAsync(http))));
        api.MapDelete("/tasks/{id}", async (HttpContext http, SyncStore store, string id) =>
        {
            await store.DeleteTaskAsync(Ctx(http), id);
            return Results.NoContent();
        });

        // ---- steps
        api.MapGet("/tasks/{taskId}/subtasks", async (HttpContext http, SyncStore store, string taskId) =>
            Json(new JsonObject { ["Value"] = await store.ListSubtasksAsync(Ctx(http), taskId) }));
        api.MapPost("/tasks/{taskId}/subtasks", async (HttpContext http, SyncStore store, string taskId) =>
            Json(await store.CreateSubtaskAsync(Ctx(http), taskId, await BodyAsync(http)), StatusCodes.Status201Created));
        api.MapPatch("/tasks/{taskId}/subtasks/{id}", async (HttpContext http, SyncStore store, string taskId, string id) =>
            Json(await store.PatchSubtaskAsync(Ctx(http), taskId, id, await BodyAsync(http))));
        api.MapDelete("/tasks/{taskId}/subtasks/{id}", async (HttpContext http, SyncStore store, string taskId, string id) =>
        {
            await store.DeleteSubtaskAsync(Ctx(http), taskId, id);
            return Results.NoContent();
        });

        // ---- assignments (shared lists): kept in the task's "Assignments"
        api.MapPost("/tasks/{taskId}/assignments", async (HttpContext http, SyncStore store, string taskId) =>
            Json(await store.CreateAssignmentAsync(Ctx(http), taskId, await BodyAsync(http)), StatusCodes.Status201Created));
        api.MapDelete("/tasks/{taskId}/assignments/{id}", async (HttpContext http, SyncStore store, string taskId, string id) =>
        {
            await store.DeleteAssignmentAsync(Ctx(http), taskId, id);
            return Results.NoContent();
        });

        // ---- sharing (SyncStore.Sharing.cs). Leaving a list and deleting a shared list: DELETE taskfolders/{id}.
        api.MapPost("/invitations", async (HttpContext http, SyncStore store) =>
            Json(await store.CreateInvitationAsync(Ctx(http), await BodyAsync(http))));
        api.MapPost("/invitations/accept", async (HttpContext http, SyncStore store) =>
            Json(await store.AcceptInvitationAsync(Ctx(http), await BodyAsync(http)), StatusCodes.Status201Created));
        api.MapGet("/invitations/{token}", async (HttpContext http, SyncStore store, string token) =>
            Json(await store.InvitationInfoAsync(Ctx(http), token)));
        api.MapDelete("/invitations/{token}", async (HttpContext http, SyncStore store, string token) =>
        {
            await store.StopSharingAsync(Ctx(http), token);
            return Results.NoContent();
        });
        api.MapGet("/taskfolders/{id}/SharingInfo", async (HttpContext http, SyncStore store, string id) =>
            Json(new JsonObject { ["MemberList"] = await store.MembersAsync(Ctx(http), id), ["IsCrossTenant"] = false }));
        api.MapGet("/taskfolders/{id}/members", async (HttpContext http, SyncStore store, string id) =>
            Json(new JsonObject { ["Value"] = await store.MembersAsync(Ctx(http), id) }));
        api.MapDelete("/taskfolders/{id}/members/{userId}", async (HttpContext http, SyncStore store, string id, string userId) =>
        {
            await store.RemoveMemberAsync(Ctx(http), id, userId);
            return Results.NoContent();
        });

        // ---- list groups
        api.MapGet("/foldergroups", async (HttpContext http, SyncStore store) =>
        {
            var token = http.Request.Query["deltaToken"].FirstOrDefault();
            var r = await store.DeltaAsync(Ctx(http), ItemKind.Group, null, token);
            return Delta(r, $"{Base(http)}foldergroups?deltaToken={r.Token}&maxPageSize=50");
        });
        api.MapPost("/foldergroups", async (HttpContext http, SyncStore store) =>
            Json(await store.CreateGroupAsync(Ctx(http), await BodyAsync(http)), StatusCodes.Status201Created));
        api.MapPatch("/foldergroups/{id}", async (HttpContext http, SyncStore store, string id) =>
            Json(await store.PatchGroupAsync(Ctx(http), id, await BodyAsync(http))));
        api.MapDelete("/foldergroups/{id}", async (HttpContext http, SyncStore store, string id) =>
        {
            await store.DeleteGroupAsync(Ctx(http), id);
            return Results.NoContent();
        });

        // ---- settings and capabilities
        api.MapGet("/settings", async (HttpContext http, SyncStore store) =>
            Json(new JsonObject { ["Value"] = await store.ListSettingsAsync(Ctx(http)) }));
        api.MapPatch("/settings/{key}", async (HttpContext http, SyncStore store, string key) =>
            Json(await store.SetSettingAsync(Ctx(http), key, await BodyAsync(http)), StatusCodes.Status201Created));
        api.MapGet("/capabilities", () => Json(new JsonObject
        {
            ["Value"] = new JsonArray(
                Capability("FlaggedEmails", false),
                Capability("FolderGroups", true),
                Capability("PushNotifications", true),
                Capability("WunderlistImport", false),
                Capability("IsSharingDisabled", false)),
        }));

        // ---- push: the app registers its FCM token. We can't push through Microsoft's Firebase project;
        //      the /realtime stream does that job. Accept and forget.
        api.MapPost("/PushNotifications/Devices", async (HttpContext http) =>
        {
            var device = await BodyAsync(http) ?? new JsonObject();
            device["SubscriptionId"] = SyncJson.NewId();
            device["UserId"] = Ctx(http).UserId;
            return Json(device);
        });
        api.MapDelete("/PushNotifications/Devices/{id}", () => Results.NoContent());

        api.MapGet("/realtime", RealtimeAsync);

        // Anything else (attachments, linked entities, ...): log it so missing endpoints show up.
        api.MapFallback((HttpContext http, ILoggerFactory lf) =>
        {
            lf.CreateLogger("TodoServer.Sync").LogWarning("Unhandled sync call {Method} {Path}{Query}",
                http.Request.Method, http.Request.Path, http.Request.QueryString);
            return Error(StatusCodes.Status404NotFound, "ErrorItemNotFound", "Not supported by this server.");
        });
    }

    /// <summary>
    /// Long-lived stream, one JSON object per line: {"Type":"KeepAlive"} and change events. The app
    /// reconnects when it ends, so it is closed after a while to keep connections fresh.
    /// </summary>
    private static async Task RealtimeAsync(HttpContext http, RealtimeHub hub, IOptions<ServerOptions> options,
        IHostApplicationLifetime lifetime)
    {
        var o = options.Value;
        var ctx = Ctx(http);
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        using var sub = hub.Subscribe(ctx.UserPk);
        // Also end on shutdown: a stream that stays open blocks it, and IIS then gives up ("Failed to gracefully
        // shutdown") and the process keeps running with its files locked. The app reconnects by itself.
        using var end = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
        end.CancelAfter(o.RealtimeMaxDuration);
        const string keepAlive = "{\"Type\":\"KeepAlive\"}";
        try
        {
            await WriteLineAsync(http, keepAlive, end.Token);
            while (!end.IsCancellationRequested)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(end.Token);
                wait.CancelAfter(o.RealtimeKeepAlive);
                try
                {
                    await sub.Reader.WaitToReadAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!end.IsCancellationRequested)
                {
                    await WriteLineAsync(http, keepAlive, end.Token);
                    continue;
                }
                while (sub.Reader.TryRead(out var line))
                    await WriteLineAsync(http, line, end.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // client went away, max duration reached or the server is stopping
        }
    }

    private static async Task WriteLineAsync(HttpContext http, string line, CancellationToken ct)
    {
        await http.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), ct);
        await http.Response.Body.FlushAsync(ct);
    }

    // ---- helpers

    private static SyncContext Ctx(HttpContext http) => new(
        http.User.UserPk(),
        http.User.FindFirstValue(BearerAuthenticationHandler.UserIdClaim)!,
        http.Request.Headers["X-Todo-Request-Id"].FirstOrDefault(),
        Origin(http));

    /// <summary>https://host[/path] of this server: Todo:PublicBaseUrl, else from the request.</summary>
    public static string Origin(HttpContext http)
    {
        var configured = http.RequestServices.GetRequiredService<IOptions<ServerOptions>>().Value.PublicBaseUrl;
        return string.IsNullOrEmpty(configured)
            ? $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}"
            : configured.TrimEnd('/');
    }

    private static string Base(HttpContext http) => $"{Origin(http)}{BasePath}/";

    private static async Task<JsonObject?> BodyAsync(HttpContext http)
    {
        try
        {
            return await JsonNode.ParseAsync(http.Request.Body) as JsonObject;
        }
        catch (JsonException)
        {
            throw SyncException.BadRequest("Invalid JSON body");
        }
    }

    private static IResult Json(JsonNode node, int status = StatusCodes.Status200OK) =>
        Results.Text(SyncJson.Serialize(node), "application/json; charset=utf-8", Encoding.UTF8, status);

    private static IResult Delta(DeltaResult r, string deltaLink) =>
        Json(new JsonObject { ["DeltaLink"] = deltaLink, ["Value"] = r.Value });

    private static JsonObject Capability(string name, bool supported) => new() { ["Name"] = name, ["IsSupported"] = supported };

    private static IResult Error(int status, string code, string message) => Json(new JsonObject
    {
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
            ["innerError"] = new JsonObject { ["code"] = code, ["message"] = message },
        },
    }, status);
}
