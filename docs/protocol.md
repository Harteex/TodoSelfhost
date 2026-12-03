# To Do sync protocol (as used by app 2.143.8740.02.beta)

Reference for building the self-hosted server. Derived from captures of the **unmodified** app
against the real service (2026-11-29, throwaway account, files in `captures/`, gitignored) plus the
decompiled code (`jadx-out/sources/com/microsoft/todos/syncnetgsw/`). Real IDs/tokens are replaced
by placeholders here. Re-inspect captures with
`.tools/mitm-venv/Scripts/python scripts/flows.py captures/03-remote-changes.flow [-d <url-substring>] [--headers]`.

Status markers: **[seen]** captured, **[code]** from decompiled code only, **[gap]** not observed.

## 1. General

- Base URL: `https://substrate.office.com/todob2/api/v1/` (our server: whatever `X1.getUrlForUser()`
  is patched to return). All JSON keys are **PascalCase** (Outlook REST v2 style).
- Request headers sent on every call [seen]:
  ```
  Authorization: Bearer <access token>
  User-Agent: Microsoft To-Do/Android/2.143.8740.00.beta
  X-AnchorMailbox: CID:<user id hex, lowercase>
  X-Todo-Request-Id: <device id, 16 hex>          (also echoed as CreatedByRequestId)
  X-PlannerEnabled: true / X-FlaggedListEnabled: false / X-TeamsFlwTaskSupported: true
  Prefer: outlook.body-content-type="HTML"
  Content-Type: application/json; charset=UTF-8
  ```
  Sync GETs also send `Prefer: odata.track-changes` and `Prefer: outlook.timezone=UTC` [code: `D0`].
  Server can ignore all of these except `Authorization`.
- Status codes [seen]: GET 200, POST 201, PATCH 200 (settings PATCH: 201), DELETE 204 (empty body).
- Error body [seen] (PATCH of a task deleted elsewhere → 404):
  ```json
  {"error":{"code":"ErrorItemNotFound","message":"Item not found",
            "innerError":{"code":"ErrorItemNotFound","message":"The specified object was not found in the store."}}}
  ```
  Delta error codes the app understands [code]: `SyncStateInvalid`, `SyncStateNotFound` (→ full resync).
- Timestamps: responses use `2026-11-29T13:04:13.5093594Z` (UTC, 7 fraction digits, `Z`); the app sends
  `2026-11-29T14:15:27.2060000Z`. Second precision `2026-11-29T11:51:54Z` is also returned (folders) and
  accepted.
- `DateTimeTimeZone` objects: `{"DateTime":"2026-12-06T00:00:00.0000000","TimeZone":"UTC"}`.
  The app may *send* other zones / date-only (`{"DateTime":"2026-12-06","TimeZone":"Europe/Berlin"}` for a
  due date); the server answers in UTC with full timestamp.
- `ChangeKey`: opaque base64 string, changes on every update. `Id`s: opaque strings (MS uses long
  base64-ish ids; subtasks use GUIDs). The app just stores them, so ours can be GUIDs.

## 2. Delta sync (the core) [seen]

Collections: `taskfolders`, `tasks?parentFolderId=<folderId>` (one per folder), `foldergroups`.

1. First sync: `GET /tasks?$expand=LinkedEntities&parentFolderId=<id>&maxPageSize=50`
   (folders: `GET /taskfolders?$select=*,AllExtensions/Com_Wunderlist_Import,AllExtensions/Com_Microsoft_Grocery_Configs&maxPageSize=50`,
   groups: `GET /foldergroups?maxPageSize=50`).
2. Response:
   ```json
   {"DeltaLink": "https://<host>/todob2/api/v1/tasks?deltatoken=<token>&maxPageSize=50&parentFolderId=<id>&$expand=LinkedEntities",
    "Value": [ <full items> ]}
   ```
   With more pages: `NextLink` instead of `DeltaLink` [code: `C1.d()` returns DeltaLink ?: NextLink].
   Item list key may be `Value` or `Values` [code].
3. Next syncs: app GETs the **DeltaLink URL verbatim** (absolute URL, so the server controls host and token).
   Response = same envelope, `Value` contains only items changed since the token, and a new DeltaLink.
   When nothing changed MS returned the **same** token back.
4. Deleted items appear in `Value` as `{"Id":"<id>","Reason":"deleted", ...}` (other fields null/irrelevant).
   Seen for tasks and folders (a list deleted on the web, inside a group). Folder groups are assumed
   identical [code: `C1.c()` is generic]. MS kept repeating the same folder delete in later deltas,
   which shows the app tolerates already-applied deletes.
5. Token param is `deltatoken` for tasks/folders but `deltaToken` for foldergroups (app doesn't care; it
   uses the link verbatim). Token contents are opaque to the app → server can use e.g. a change sequence
   number.

When is sync triggered: app start, pull-to-refresh, after local writes, and on a `/realtime` event.

## 3. Endpoints

### Settings and capabilities [seen]
`GET /settings` →
```json
{"Value":[{"Key":"PhysicalEnvironment","Value":"Prod"}]}
```
(After changes, more keys appear, e.g. `WunderlistImportStatus`, `SoundOnCompletion`.)

`PATCH /settings/<Key>` body `{"Value":"false"}` → 201 `{"Key":"SoundOnCompletion","Value":"false"}`.
Values are always strings. Seen keys: `WunderlistImportStatus` ("Hide"), `SoundOnCompletion`.

`GET /capabilities` →
```json
{"Value":[{"Name":"FlaggedEmails","IsSupported":false},{"Name":"FolderGroups","IsSupported":true},
          {"Name":"PushNotifications","IsSupported":true},{"Name":"WunderlistImport","IsSupported":true},
          {"Name":"IsSharingDisabled","IsSupported":false}]}
```
Ours: probably `PushNotifications:false`, `WunderlistImport:false`, `IsSharingDisabled:true` (to test).

### Folder groups [seen]
`POST /foldergroups` `{"OrderDateTime":"2026-11-29T06:03:42.0000000Z","Name":"Group"}` → 201
`{"Id":"<id>","OrderDateTime":"...","Name":"Group"}`. Lists join a group via `ParentFolderGroupId`.
Delta GET as above. Rename: `PATCH /foldergroups/<id>` `{"Name":"..."}` → 200 group. Delete:
`DELETE /foldergroups/<id>` → 204 when empty, **400** `{"error":{"code":"invalidRequest","message":"Folder Group is
not empty","innerError":{"code":"FolderGroupNotEmpty"}}}` otherwise. "Ungroup lists" in the app sends the DELETE
first and then moves each list out (`PATCH taskfolders/<id>` `{"ParentFolderGroupId":null}`), so at Microsoft the
empty group stays. The app only offers "Delete group" for an empty group. Ours ungroups and deletes instead
(the group disappears on "Ungroup lists", which is what the button suggests).

### Task folders (lists) [seen]
`POST /taskfolders` request:
```json
{"SortType":0,"OrderDateTime":"2026-11-29T11:51:54.3110000Z","ShowCompletedTasks":true,
 "ThemeBackground":"mountain","ThemeColor":"dark_purple","SortAscending":false,
 "ParentFolderGroupId":null,"Name":"My test list"}
```
201 response = full folder object:
```json
{"ChangeKey":"<ck>","Id":"<folderId>","IsDefaultFolder":false,"IsSharedFolder":false,"IsOwner":true,
 "Name":"My test list","CreatedWithLocalId":"","OrderDateTime":"2026-11-29T11:51:54Z","SharingLink":null,
 "ShowCompletedTasks":true,"SortAscending":false,"SortType":0,"ThemeBackground":"mountain",
 "ThemeColor":"dark_purple","ExcludeFromSuggestions":false,"FolderType":null,"SyncStatus":"Synced",
 "SharingStatus":"NotShared","ParentFolderGroupId":null,
 "AllExtensions":{"Com_Microsoft_Grocery_Configs":{"BannerCounter@odata.type":"#Int64","BannerCounter":0,
                  "IsGrocery":false,"AutoSuggestSetting":"DISABLED"}}}
```
- Every account has exactly one default folder: `"Name":"Tasks","IsDefaultFolder":true,"OrderDateTime":null,
  "ThemeColor":"blue","SortAscending":true`. The server must create it for new users.
- `PATCH /taskfolders/<id>` (optionally `?$select=*,AllExtensions/Com_Microsoft_Grocery_Configs`) with partial
  object (rename, theme, `ParentFolderGroupId`, `AllExtensions`) → 200 full object. Server = merge fields.
- `DELETE /taskfolders/<id>` → 204. Tasks in it are gone too.
- Theme values seen: `ThemeColor` `blue|dark_blue|dark_purple|photo_desert`, `ThemeBackground` `mountain`.
  Store as opaque strings.

### Tasks [seen]
`POST /taskfolders/<folderId>/tasks` request:
```json
{"Status":"NotStarted","OrderDateTime":"2026-11-29T14:15:27.2060000Z","Recurrence":null,"UncommittedDue":false,
 "CommittedOrder":null,"IsReminderOn":false,"ReminderDateTime":null,
 "CreatedWithLocalId":"LOCAL_ID_android:<deviceId>$:<32 hex>","DueDateTime":null,"ParentFolderId":"<folderId>",
 "Subject":"Hej","CommittedDay":null,"Importance":"Normal","CompletedDateTime":null,"PostponedDay":null,
 "BodyLastModifiedTime":null,"Body":{"Content":null,"ContentType":"HTML"},"IsIgnored":false}
```
201 response = full task object (also the shape inside delta `Value`):
```json
{"Body":{"Content":"","ContentType":"HTML"},"BodyLastModifiedTime":null,"DueDate":null,"StartDateTime":null,
 "ChangeKey":"<ck>","CommittedDay":null,"CommittedOrder":null,"CompletedDateTime":null,
 "CreatedDateTime":"2026-11-29T13:04:13.5093594Z","CreatedWithLocalId":"LOCAL_ID_android:...","DueDateTime":null,
 "Id":"<taskId>","UncommittedDue":false,"IsIgnored":false,"IsImported":false,"IsReminderOn":false,
 "LastModifiedDateTime":"2026-11-29T13:04:13.5482416Z","OrderDateTime":"2026-11-29T14:15:27.2060000Z",
 "ParentFolderId":"<folderId>","PostponedDay":null,"Recurrence":null,"ReminderDateTime":null,
 "Status":"NotStarted","Subject":"Hej","Source":null,"CreatedByRequestId":"<deviceId>","AllExtensions":null,
 "Importance":"Normal","CreatedByUser":{"Id":"<USERID>","PrincipalName":null,"DisplayName":null,"SmtpAddress":null},
 "CompletedByUser":null,"Categories":[],"Sensitivity":"Normal",
 "Subtasks":[ ... ], "LinkedEntities":[ ... ]}
```
`CreatedWithLocalId` is how the app matches the server copy to its local row: **echo it back**.

`PATCH /tasks/<taskId>` with only the changed fields → 200 full task. Observed bodies:
| Change | PATCH body |
|---|---|
| note | `{"BodyLastModifiedTime":"...Z","Body":{"Content":"<html>...<div dir=\"auto\">Note here</div>...</html>","ContentType":"HTML"}}` |
| complete | `{"Status":"Completed","IsReminderOn":false,"CompletedDateTime":{"DateTime":"2026-11-29","TimeZone":"UTC"}}` |
| uncomplete | `{"Status":"NotStarted","IsReminderOn":false,"CompletedDateTime":null}` |
| important | `{"Importance":"High","OrderDateTime":"..."}` (`Normal`/`High`) |
| My Day | `{"CommittedOrder":"2026-11-29T14:27:02.9910000Z","PostponedDay":null,"CommittedDay":"2026-11-29"}` |
| reminder | `{"IsReminderOn":true,"ReminderDateTime":{"DateTime":"2027-04-08T15:00:00.0000000Z","TimeZone":"UTC"}}` |
| due + recurrence | `{"Recurrence":{"FirstDayOfWeek":"Sunday","Interval":1,"IntervalType":null,"RecurrenceType":"Yearly","WeekDays":[]},"UncommittedDue":false,"DueDateTime":{"DateTime":"2026-12-06","TimeZone":"Europe/Berlin"}}` |

Server normalisations seen in responses (copy them):
- `CompletedDateTime` returned as `{"DateTime":"2026-11-28T23:00:00.0000000","TimeZone":"UTC"}` (local
  midnight of the completion day in UTC) with `CompletedByUser:{"Id":...}`.
- `CommittedDay` returned as `"2026-11-29T00:00:00Z"`, `CommittedOrder` as `"2026-11-29T14:27:02Z"`.
- `DueDateTime` returned as UTC midnight `{"DateTime":"2026-12-06T00:00:00.0000000","TimeZone":"UTC"}`.
- `Recurrence`: MS returns only `{"RecurrenceType":"Weekly","CompletingWillTriggerAnotherRecurrence":true}`
  (Yearly and Weekly seen), dropping `Interval`, `WeekDays` and the rest, even in deltas. The parser
  (`C2002f1`) reads `RecurrenceType`, `IntervalType`, `Interval` (default 1), `WeekDays`, `FirstDayOfWeek`
  when present. **Ours: store and return the full object the app sent** plus
  `CompletingWillTriggerAnotherRecurrence:true`, so the other phone gets the real pattern.
  Weekly request: `{"Recurrence":{"FirstDayOfWeek":"Sunday","Interval":1,"IntervalType":null,"RecurrenceType":"Weekly","WeekDays":["Sunday"]},"UncommittedDue":false,"DueDateTime":{"DateTime":"2026-11-29","TimeZone":"Europe/Berlin"}}`.
  Adding a recurrence in the app also sets due = today if none was set (sent in the same PATCH).
- "My Day" for a task due today is **app-local**: no `CommittedDay` is sent, and the server returns
  `CommittedDay:null`. Only adding a task to My Day by hand sends `CommittedDay`.
- **Completing a recurring task is handled by the server** [seen]. The app sends the normal "complete"
  PATCH for task X. The server then:
  1. **advances X itself** (same Id): `Status:"NotStarted"`, `CompletedDateTime:null`, `DueDateTime` moved to
     the next occurrence (weekly: +7 days, 2026-11-29 → 2026-12-06), recurrence kept
     (`CompletingWillTriggerAnotherRecurrence:true`). That is the PATCH response.
  2. **creates a new task** (new Id, same list, same Subject) as the completed copy: `Status:"Completed"`,
     `CompletedDateTime` set, the old `DueDateTime`, `Recurrence.CompletingWillTriggerAnotherRecurrence:false`.
     It reaches the app through the next task delta.
  Our server must do the same, including the next-date calculation for daily, weekly (WeekDays),
  monthly and yearly with `Interval`.
  All types seen (2026-12-03, due Thu 2026-12-03, app requests): `Daily` → 12-04, `WeekDays` → Fri 12-04,
  `Weekly` `["Thursday"]` → 12-10, `Monthly` → 2027-01-03, `Yearly` → 2027-12-03,
  `{"Interval":2,"IntervalType":"Weeks","RecurrenceType":"Custom","WeekDays":["Monday","Thursday"]}` → Mon 12-14
  (weeks start on `FirstDayOfWeek` Sunday). The app always sends `FirstDayOfWeek`, `Interval`, `IntervalType`
  (null unless Custom) and `WeekDays` (`[]` when unused). These are test cases in `RecurrenceTests`.
- HTML body: MS reformats with `\r\n`; returning the app's HTML unchanged should be fine.

Moving a task to another list [seen]: `PATCH /tasks/<id>` `{"OrderDateTime":"...","ParentFolderId":"<newFolderId>"}`
→ 200; **the task keeps its Id**. It then shows up in the new folder's delta. The old folder's next delta
was empty (the moving device already knew). Ours: in the old folder's delta, report the task as
`{"Id":...,"Reason":"deleted"}` for other devices. That's harmless, because the app upserts by Id
when it appears in the new folder.

`DELETE /tasks/<id>` → 204, empty body [seen].

Assignments and attachments: see below. Sharing: see "Shared lists" below.

### Attachments [seen, 2026-12-03]
- Upload: `POST /tasks/<id>/attachments`, `multipart/form-data` with two parts: `jsonMetadata`
  (`application/json`, `{"Name":"attach-test.txt"}`) and `attachment` (the file, with its own `Content-Type`).
  → 201 `{"Id":"<attId>","ContentType":"text/plain","Name":"attach-test.txt","LastModifiedDateTime":"...Z","Size":282}`
  (`Size` is Microsoft's storage size, not the 16 bytes sent).
- In the task they appear as **linked entities** (task GETs use `$expand=LinkedEntities`):
  ```json
  "LinkedEntities":[{"Id":"<attId>","WebLink":"/todob2/api/v1/tasks/<id>/attachments/<attId>/$value",
    "EntityType":"file","EntitySubType":"exchange-file-attachment",
    "Preview":{"PreviewText":null,"Size":282,"ContentType":"text/plain","LastModifiedDateTime":"...Z",
               "ContentDescription":{"Label":"TXT","Type":null}},
    "DisplayName":"attach-test.txt","ApplicationName":"Outlook"}]
  ```
- Download: `GET <WebLink>` (relative to the host) → 200, raw bytes, `Content-Type` of the file,
  `Content-Disposition: attachment; filename=...; filename*=UTF-8''...`. The uploading device opens its local copy
  (no request); another device downloads on the first tap and opens on the second.
- Delete: `DELETE /tasks/<id>/linkedentities/<attId>` → 204.
- Allowed in shared lists too (copied to every member's copy). The app once uploaded the same file twice, 2 s
  apart (two POSTs, both 201): the other member then saw it twice. Not our problem to fix.

### Assignments (shared lists) [seen, 2026-12-03]
- `POST /tasks/<id>/assignments` `{"OrderDateTime":"...","Assignee":{"Id":"<userId>"}}` → 201
  `{"Id":"<guid>","Assigner":{"Id":"<userId>",...null},"Assignee":{"Id":"<userId>",...null},"AssignedDateTime":"...Z","OrderDateTime":"..."}`
  (user objects with `PrincipalName`, `DisplayName`, `SmtpAddress` null).
- Embedded in the task as `"Assignments":[...]` (`[]` when none), **same guid in every member's copy**.
- `DELETE /tasks/<id>/assignments/<guid>` → 204, from any member's copy. "Assigned to me" is computed by the app.

### Subtasks (steps) [seen]
- `POST /tasks/<taskId>/subtasks` `{"OrderDateTime":"2026-11-29T12:06:42.6570000Z","IsCompleted":false,"Subject":"Steppy"}`
  → 201 `{"CompletedDateTime":null,"CreatedDateTime":"...Z","Id":"<guid>","OrderDateTime":"...","IsCompleted":false,"Subject":"Steppy","ExternalId":null}`
- `PATCH /tasks/<taskId>/subtasks/<id>` `{"IsCompleted":true}` → 200 full subtask (`CompletedDateTime` set by server).
- `DELETE /tasks/<taskId>/subtasks/<id>` → 204.
- Steps come down **embedded in the task** (`"Subtasks":[...]`) in task delta; a step change also bumps the
  parent task into the next delta.

### Shared lists [seen, app 2.178, 2026-12-03]
Captured with two accounts (owner A, member B) signed in to the same official app.

**Model: every member has their own copy.** B's copy of the list has a **different folder Id** from A's, and
every task in it has a different task Id per member too (a new folder Id again after leaving and re-joining).
Steps (subtasks) keep the same Id in all copies. The server copies shared fields to every member's copy; each
copy shows up in that member's own delta as a normal change. `CreatedWithLocalId` and task `OrderDateTime` are
the same in every copy; `CreatedDateTime`, `ChangeKey` and the Ids are per copy.

| Field | Shared or per member |
|---|---|
| List `Name`, `ThemeColor` (only the owner can change them; the app offers no rename to a member) | shared |
| List `OrderDateTime`, `SortAscending`/`SortType`, `ParentFolderGroupId`, `AllExtensions` (grocery config) | per member |
| Task `Subject`, `Body` (note), `Importance` (star), `DueDateTime`, `Status`/completion, `Subtasks` | shared |
| Task `CommittedDay`/`CommittedOrder` (My Day), `IsReminderOn`/`ReminderDateTime` | per member |

New task fields: `CreatedByUser` / `CompletedByUser` = `{"Id":"<userId>","PrincipalName":null,"DisplayName":null,
"SmtpAddress":null}` (user id = the 16 hex chars of the account, as in `CID:`). Completing a task also sends
`"IsReminderOn":false`. Folder fields: `IsSharedFolder` (true for owner and members), `IsOwner`,
`SharingLink` (same link in every copy), `SharingStatus` = `NotShared` | `Open` | `Closed`.

Calls (all relative to `todob2/api/v1/`):
- **Share** (owner): `POST invitations` `{"TaskFolderId":"<folderId>"}` → 200 with the **whole folder**
  (`IsSharedFolder:true`, `SharingStatus:"Open"`, `SharingLink:"https://to-do.microsoft.com/sharing?InvitationToken=<token>"`;
  token 86 base64url chars).
- **Invitation info**: `GET invitations/<token>` → 200 `{"FolderDisplayName","OwnerDisplayName","OwnerAvatarUrl",
  "IsCrossTenant":false}`; unknown/revoked token → 404 `{"error":{"code":"itemNotFound","message":"Item not found"}}`
  (app: "Can't join list"). The app asks this **with every signed-in account** (for its account chooser:
  "Join list" → "Choose an account").
- **Join**: `POST invitations/accept` `{"OrderDateTime":"<now>","InvitationToken":"<token>"}` → **201** with the
  member's new folder (`IsOwner:false`, `SyncStatus:"InProgress"`, own Id). The tasks then come with the folder's
  normal task delta.
- **Members**: `GET taskfolders/<folderId>/SharingInfo` (each member with their own folder Id) →
  `{"MemberList":[{"AvatarUrl","DisplayName","Id":"<userId>","IsOwner","TaskFolderId":"<caller's folderId>",
  "Status":"Succeeded"}],"IsCrossTenant":false}`. `GET taskfolders/<id>/members` was not called.
- **Limit access** (owner, switch in "Manage access"): `PATCH taskfolders/<id>` `{"SharingStatus":"Closed"}`; the
  link stops working (404 above), members stay. Turning it off: `{"SharingStatus":"Open"}` → response has a
  **new** `SharingLink` token. Members see the new `SharingStatus` in their folder delta.
- **Remove member** (owner, X in the member list): `DELETE taskfolders/<ownerFolderId>/members/<userId>` → 204.
  The member's copy is deleted at once: their next folder delta has `{"Id":"<folderId>","Reason":"deleted"}` (no task
  tombstones), their writes to it get 404 `ErrorItemNotFound`, `SharingInfo` returns an empty `MemberList`.
  But a task the removed member created right after removal (POST → 404) **still appeared in the owner's copy**
  (with the member as `CreatedByUser`): a race or bug at Microsoft. Ours: refuse and change nothing.
- **Leave** (member): `DELETE taskfolders/<memberFolderId>` → 204, i.e. the same call as deleting a list.
- **Stop sharing** (owner): `DELETE invitations/<current token>`; Microsoft answered 500 twice, but the link
  stopped working anyway and the owner's copy later came back as `IsSharedFolder:false`, `SharingStatus:"NotShared"`.
  Sharing it again (`POST invitations`) worked and gave a new token.
- **Owner deletes the shared list**: plain `DELETE taskfolders/<ownerFolderId>` → 204 (the app warns that all
  members lose access). Every member's next folder delta has a tombstone for their copy (no task tombstones).
- Task moved **into or out of** a shared list (`PATCH tasks/<id>` with the new `ParentFolderId`): the mover gets a
  tombstone for the old Id and the task under a **new Id** each time (unlike a move between own lists, which keeps
  the Id); `CreatedDateTime` and `CreatedWithLocalId` stay. The other member got it **only through realtime**
  (`Created`/`Updated` with the full task of their own copy, then `Deleted`), no delta request in between: the
  app applies realtime payloads directly. So for the server: a delete plus a create, notified per member.
- **Recurring task completed by a member**: same as for one user (the task is advanced, same Id; a completed copy
  with a new Id, `CompletedByUser` = the completer, `CreatedByUser` unchanged). Every member gets both in their
  own copy, each copy with its own Ids.
- Opening your **own** list's invitation link just opens the list (no accept call).
- Assignments and attachments work in shared lists: see "Assignments" and "Attachments".
- Changes reach the other member via the normal deltas and realtime, sometimes a minute or so later
  (rename and colour arrived in separate syncs).

### Realtime push (`GET /realtime`) [seen]
Long-lived **server-sent events** stream. Request header `long-polling: true`, `accept-encoding: identity`.
Response `200`, `Content-Type: text/event-stream`. App reconnects about every minute. Events are JSON objects:
```json
{"Type":"KeepAlive"}
{"Id":"<entity id>","RequestId":"<X-Todo-Request-Id of the writer>","Operation":"Created|Updated|Deleted",
 "Type":"TaskFolder|Task|Setting|FolderGroup|TaskFolderMember","Payload":{ <full object, {} for Deleted> }}
```
`TaskFolderMember` (shared lists): `Id` = the member's user id, `Payload` = the member object (see "Shared
lists"), `Operation` `Created` on join, `Deleted` on removal (payload filled in, not `{}`).
The app syncs when it gets one. Minimal server option: keep-alives only plus sync on refresh; better: emit
one event per change so the other phone syncs at once. (In the log the same event shows up many times.
Either MS re-sends it or the capture logged it repeatedly; not relevant for our server.)

### Push notifications (FCM) [seen]
`POST /PushNotifications/Devices`
`{"DeviceNotificationId":"<FCM token>","DeviceLanguage":"en-US","PushToSync":true,"DeviceId":"<deviceId>","PushNotificationPlatform":"GCM","PackageId":"com.microsoft.todos.android"}`
→ 200 echo with `SubscriptionId`, `UserId`. Ours: accept and ignore (we can't send FCM to MS's Firebase project).

### Other calls seen
- `GET https://substrate.office.com/profileb2/v2.0/me/V1Profile` (OneAuth path, big Graph-style profile; app uses
  `names[0].givenName/lastName`, `accounts[0].passportMemberName`, `ageGroup`).
- `GET imageB2/v1.0/me/image/$value` → 404 when no avatar (fine to always 404).
- `outlook.office365.com/autodiscover/autodiscover.json/v1.0/CID:<id>` (endpoint discovery, will be patched out).
- Telemetry/config (ignore/block): `mobile.pipe.aria.microsoft.com`, `in.appcenter.ms`,
  `config.edge.skype.com` (flight config), `oneclient.sfx.ms`, Firebase.

## 4. Auth

The capture used **OneAuth** (`login.microsoftonline.com/consumers/oauth2/v2.0/{authorize,token}` and
`login.live.com`), which we will not reimplement. The patch forces the legacy WebView flow, whose
shape comes from code [code]:
1. WebView opens `https://login.live.com/oauth20_authorize.srf?client_id=000000004C18365E&response_type=code&redirect_uri=https://login.live.com/oauth20_desktop.srf&scope=...`
   (built in `MsaSignInActivity.N0/O0`). Our server serves a login form there.
2. On success, redirect to `https://login.live.com/oauth20_desktop.srf?code=<code>` (the app matches with a
   lowercase `startsWith`, so the host/path must match what `B$a` is patched to).
3. `POST oauth20_token.srf` (form-encoded, `grant_type=authorization_code|refresh_token`) →
   `{"access_token":"...","refresh_token":"...","user_id":"...","expires_in":3600,"token_type":"bearer"}`
   (`W0$a`; check exact fields needed when implementing).
4. Profile: legacy path calls `profile/v1.0/me/profile` (`m2`) → `{"names":[{"givenName","lastName"}],
   "accounts":[{"passportMemberName","userPrincipalName","ageGroup"}]}`.
The user id is used as `CID:<id>` and in `CreatedByUser.Id` (16 hex uppercase at MS).

## 5. Open gaps (do if needed, still possible until 2027-06-30)
- `NextLink` paging (more than 50 items).
- `SyncStateInvalid` error body/status.
