using System.Net;
using Microsoft.EntityFrameworkCore;
using TodoServer.Data;

namespace TodoServer.Sync;

/// <summary>
/// GET /sharing?InvitationToken=...: the page a sharing link opens in the browser. The app can't claim links to
/// every self-hosted server, so the page hands the token to the app with a button to
/// todo-selfhost://sharing?InvitationToken=... (the patched app's deep link). Anonymous, like Microsoft's
/// to-do.microsoft.com/sharing page: whoever has the link sees the list name and the owner's name.
/// </summary>
public static class SharingPage
{
    public const string AppScheme = "todo-selfhost";

    public static void MapSharingPage(this IEndpointRouteBuilder app)
    {
        app.MapGet("/sharing", async (HttpContext http, TodoDbContext db) =>
        {
            var token = http.Request.Query["InvitationToken"].FirstOrDefault() ?? "";
            var share = token.Length == 0 ? null
                : await db.SharedFolders.AsNoTracking().SingleOrDefaultAsync(s => s.Token == token && s.IsOpen);
            if (share is null)
                return Html(http, Page("Invitation", "<p>This invitation link doesn't work any more. Ask the person who " +
                                                      "shared the list for a new one.</p>"), StatusCodes.Status404NotFound);

            var owner = await db.Users.AsNoTracking().SingleAsync(u => u.Id == share.OwnerUserPk);
            var member = await db.SharedFolderMembers.AsNoTracking().SingleAsync(m => m.SharedFolderPk == share.Pk && m.IsOwner);
            var folder = await db.Items.AsNoTracking()
                .SingleAsync(i => i.UserPk == owner.Id && i.Kind == ItemKind.Folder && i.ItemId == member.FolderId);
            var name = SyncJson.Str(SyncJson.Parse(folder.Json)["Name"]) ?? "";
            var appLink = $"{AppScheme}://sharing?InvitationToken={Uri.EscapeDataString(token)}";
            return Html(http, Page($"Join {name}", $"""
                <p><strong>{E(SyncStore.DisplayName(owner))}</strong> shared the list <strong>{E(name)}</strong> with you.</p>
                <a class="button" href="{E(appLink)}">Open in To Do</a>
                <p class="note">You need the To Do app for this server, signed in to an account on
                <strong>{E(http.Request.Host.Host)}</strong>. If the button does nothing, open this link on the
                phone where that app is installed.</p>
                """));
        });
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);

    private static string Page(string title, string body) => $$"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{E(title)}}</title>
        <style>
          :root { color-scheme: light dark; --accent: #2564cf; }
          body { font-family: system-ui, sans-serif; margin: 0; padding: 32px 20px; background: Canvas; color: CanvasText; }
          main { max-width: 360px; margin: 0 auto; }
          h1 { font-size: 1.5rem; font-weight: 600; margin: 0 0 24px; }
          .button { display: block; margin-top: 24px; text-align: center; font-size: 1rem; padding: 12px; border-radius: 6px;
            background: var(--accent); color: #fff; font-weight: 600; text-decoration: none; }
          .note { margin-top: 24px; font-size: .9rem; color: GrayText; }
        </style>
        </head>
        <body>
        <main>
          <h1>To Do</h1>
          {{body}}
        </main>
        </body>
        </html>
        """;

    private static IResult Html(HttpContext ctx, string html, int status = StatusCodes.Status200OK)
    {
        var h = ctx.Response.Headers;
        h.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'";
        h.XFrameOptions = "DENY";
        h.XContentTypeOptions = "nosniff";
        h["Referrer-Policy"] = "no-referrer";
        h.CacheControl = "no-store";
        return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
    }
}
