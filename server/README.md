# TodoServer

Self-hosted replacement for the Microsoft To Do backend, for the patched app in the repo root.
ASP.NET Core (.NET 10) + SQLite. Protocol reference: `../docs/protocol.md`.

The login.live.com-style OAuth2 sign-in the app's WebView uses, the profile endpoints, and the sync API.

| Endpoint | Purpose |
|---|---|
| `GET/POST /auth/oauth20_authorize.srf` | HTML login form, then 302 to `RedirectUri?code=...&state=...` |
| `GET /auth/oauth20_desktop.srf` | redirect target (the WebView reads the code from its URL) |
| `POST /auth/oauth20_token.srf` | `authorization_code` and `refresh_token` grants |
| `GET /profile/v1.0/me/profile`, `GET /{v1.0,beta}/me` | user profile (two variants, picked by an app flag) |
| `/todob2/api/v1/taskfolders`, `tasks`, `tasks/{id}/subtasks`, `foldergroups` | lists, tasks, steps, groups: delta GET + POST/PATCH/DELETE |
| `/todob2/api/v1/settings`, `capabilities`, `PushNotifications/Devices` | settings (strings), fixed capabilities, push registration (ignored) |
| `GET /todob2/api/v1/realtime` | change notifications for the user's other devices (one JSON object per line) |
| `/todob2/api/v1/invitations`, `invitations/accept`, `invitations/{token}`, `taskfolders/{id}/SharingInfo`, `members` | shared lists (below) |
| `/todob2/api/v1/tasks/{id}/assignments` | "Assign to" a member of a shared list |
| `GET /sharing?InvitationToken=...` | page a sharing link opens: "Open in To Do" button → `todo-selfhost://sharing?...` |

How sync works (`src/TodoServer/Sync/`): lists, tasks and groups are stored as the JSON objects the
app sees (steps inside their task), so fields the app sends come back unchanged. Each write gets the
user's next change number; the delta token is `<DatabaseId>.<number>`, and a delta returns everything
with a higher number plus tombstones (`{"Id":..,"Reason":"deleted"}`) for deletions and moved tasks.
Everything comes in one page (the app's `maxPageSize=50` is ignored; tested with 2000 tasks in a list).
Sync JSON is gzip-compressed when the client asks (it does), but never `/realtime` or the sign-in/token
responses. Completing a recurring task is done here, like the real service: the task moves to its next
due date and a completed copy is added. Details: `../docs/protocol.md`.

Shared lists (`Sync/SyncStore.Sharing.cs`), as Microsoft does them: users on the same server share a list by
link. Every member has their own copy of the list and its tasks (own Ids; the copies of a task have the same
`ShareKey`), and every write to a task in a shared list is copied to the other members' copies, except My Day
and reminders, which stay per member. Name and theme belong to the owner; position, sorting and group are each
member's own. The owner can limit access (the link stops working; opening it again makes a new link), remove
members, stop sharing or delete the list for everyone; a member leaves by deleting their copy. The sharing link
points to `/sharing` on this server (set `Todo:PublicBaseUrl` if the server is reached under another address
than the one in the requests). Invitation tokens are kept out of the log. Deleting a user who owns a shared list
leaves the members' copies as ordinary lists.

## Build, test, run

```
dotnet test                      # from server/
dotnet run --project src/TodoServer -- --urls http://127.0.0.1:5080
```

Build for deployment (output in `dist\server\` at the repo root; needs the ASP.NET Core 10 runtime / Hosting
Bundle on the server):
```
dotnet publish src/TodoServer -c Release -r win-x64 --self-contained false -o ..\dist\server
```
Then copy the contents of `dist\server\` to the server. `appsettings.Production.json` is not part of the output,
so updates don't overwrite it.

## Users

Passwords are prompted for (at least 10 characters), hashed with ASP.NET Core Identity's PBKDF2 hasher.

```
TodoServer user add <username> [<given name> [<last name>]]
TodoServer user passwd|unlock|revoke|delete <username>
TodoServer user list
```
(`dotnet run --project src/TodoServer -- user add ...` during development.)

## Backup

`TodoServer backup` writes a consistent copy of the live database (SQLite online backup, safe while the
server runs) to `<BackupDirectory>/todo-<yyyyMMdd-HHmmss>.db`, checks its integrity, gives the copy a new
`DatabaseId`, and deletes its copies older than `BackupRetentionDays`. Exit code 0/1. Run it nightly from a
scheduled task or cron job.

Delta tokens are `<DatabaseId>.<change number>`. A restored backup has a different `DatabaseId`, so every
app gets `SyncStateNotFound` and resyncs instead of trusting positions from the lost newer history.

## Configuration (`appsettings.json`, or env vars like `Todo__RedirectUri`)

| Key | Default | Notes |
|---|---|---|
| `ConnectionStrings:Default` | `Data Source=todo.db` | relative to the working directory |
| `Todo:RedirectUri` | — | **required**: `https://<host>/auth/oauth20_desktop.srf`, lowercase, no "code" in it. Must equal the URL patched into the app |
| `Todo:AccessTokenLifetime` | 1 day | |
| `Todo:RefreshTokenIdleLifetime` | 180 days | sliding; tokens are not rotated |
| `Todo:MaxFailedLogins` / `LockoutDuration` | 5 / 15 min | per-account lockout |
| `Todo:AuthRequestsPerMinute` | 20 | per-IP rate limit for login and token endpoints |
| `Todo:RequireHttps` | false | redirect GET/HEAD to https, reject other plain-HTTP requests, send HSTS |
| `Todo:PublicBaseUrl` | (request host) | `https://host` for the absolute DeltaLinks; only needed behind a host-rewriting proxy or for local tests |
| `Todo:RealtimeKeepAlive` / `RealtimeMaxDuration` | 15 s / 4 min | `/realtime` keep-alive interval and stream lifetime |
| `Todo:BackupDirectory` | `backups` | where `TodoServer backup` writes; relative = relative to the database's folder |
| `Todo:BackupRetentionDays` | 30 | `TodoServer backup` deletes its older copies (never the newest) |
| `Todo:LogDirectory` | `logs` | daily `todo-yyyyMMdd.log`; relative = relative to the database's folder; empty = no log file |
| `Todo:LogRetentionDays` | 30 | older log files are deleted |

The log file has one line per request (method, path, status, duration, user id, app id, IP; no query string
for `/auth/...`, never tokens or passwords) plus warnings and errors, e.g. `Unhandled sync call ...` for app
features the server doesn't implement. Levels follow the usual `Logging:LogLevel` settings (provider alias
`File`, e.g. `Logging:File:LogLevel:TodoServer.Requests = Warning` to drop the request lines).

## Testing with the app against a local server

The app asks for the server address at sign-in and checks `GET /.well-known/todo-server` (answers
`{"server":"todo-selfhost","version":1}`) first. To try server changes without deploying, give a local
server a made-up host: run it with `Todo__RedirectUri=https://todo.test/auth/oauth20_desktop.srf`,
`Todo__PublicBaseUrl=https://todo.test`, `--urls http://127.0.0.1:5080` and its own database, create a
user in it, and start mitmweb with `-s scripts/mitm_addon.py -s scripts/mitm_local_server.py
--set connection_strategy=lazy` (forwards `todo.test` to `127.0.0.1:5080`; the name doesn't resolve).
The emulator must use the proxy (`scripts/mitm-setup.ps1`). Sign in with server `todo.test`.
`TODO_LOCAL_HOST=todo2.test` (with matching server settings) gives a second one next to it.

## Deployment

On IIS (ASP.NET Core Module, in-process hosting; `web.config` is included), set
`Todo:RequireHttps=true` when the site also has a plain-HTTP binding.

Elsewhere: run behind a TLS-terminating reverse proxy on the same host (e.g. Caddy with automatic
Let's Encrypt), proxying to `http://127.0.0.1:<port>`. `X-Forwarded-For/Proto` are trusted from
loopback only. The `/realtime` endpoint is a long-lived SSE stream, so the proxy must
not buffer responses.

Security model: codes, access tokens and refresh tokens are 256-bit random strings stored only
as SHA-256 hashes; codes are single use (5 min) and bound to client_id + redirect_uri;
`user revoke` signs out every device.
