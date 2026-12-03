# CLAUDE.md

Patches for the Microsoft To Do Android app, **2.178.1030.02 release build, arm64-v8a**, so that it syncs
with a self-hosted server (`server/`). The repo holds only the patch set (`patches/app.patch`), our Java
helpers (`patches-src/`), scripts and the server. `.\scripts\setup.ps1 -Apk <apk>` decodes the APK with
apktool 3.0.3 into **`app/`** (gitignored: Microsoft's code, never commit it or put it in the patch-free
parts of the repo) and applies the patches. `app/` is its own git repo: tag `baseline` = the plain decode,
commit "Patches" = the applied patch set.
The patched app is installed as package **`com.harteex.todos`** (manifest patch), next to the official
`com.microsoft.todos`. Use the new name with adb (`monkey -p`, `pm clear`, `uninstall`). Java/smali class
names are unchanged (`com.microsoft.todos.*`). versionCode is 11032 (`apktool.yml`).
**Server address:** chosen on the sign-in screen and stored per account (`patches-src/.../Server.java`). The
`https://server.invalid` strings in smali are only a placeholder that `Server` replaces (`.invalid` never
resolves, so a URL that misses `Server` fails instead of reaching some real host); a new URL spot must go
through `Server.forUser/forUserId/forSignIn` too.
**Wire protocol (endpoints, JSON shapes, delta sync, realtime): `docs/protocol.md`** (from real captures).
Capture tooling: `scripts/mitm-setup.ps1`, `scripts/mitm_addon.py`, `scripts/flows.py`.
App against a local server: `scripts/mitm_local_server.py` (see `server/README.md`). In Git Bash use
`-s` addons, not `--map-remote` (its argument got mangled and silently matched nothing).
**Server: `server/`** (.NET 10 / ASP.NET Core / EF Core SQLite). `cd server; dotnet test`. New EF migration:
`dotnet ef migrations add <Name> --project src/TodoServer --output-dir Data/Migrations` (local tool in
`server/dotnet-tools.json`). See `server/README.md`.

## Working rules
- App source is **smali** in `app/` (no Java). Most names are obfuscated (R8) and **change with every app
  version**. A read-only Java view helps a lot: run jadx on the APK (e.g. into `jadx-out/`, gitignored),
  grep there first, then patch the matching smali.
- After changing `app/`: `.\scripts\export-patch.ps1` writes `patches/app.patch` (everything in `app/` that
  differs from `baseline`, except the generated `smali_classes3/com/harteex/`). Commit the patch.
- **Windows case collisions:** apktool renames files whose names differ only by case (e.g. `x.1.smali`
  holds a class whose name collides with `X`; a `p9.1/` dir holds package `p9`).
  **Never trust filenames. Find a class by its `.class` line** (inside `app/`):
  `git grep -l '^\.class.* Lcom/microsoft/todos/auth/m6;' -- 'smali*'` (git grep is much faster than grep -r).
- `.source "Foo.kt"` lines reveal original class names. Use them to navigate, and to re-find classes
  after an app update (`git grep -l -F '.source "UserManager.kt"' -- 'smali*'`).
- Don't modify the source APK or `app/original/`. Don't rename or move smali files.
- Keep patches minimal and mark them with a comment `# PATCH: <reason>` (`<!-- PATCH: -->` in XML) so they are
  greppable: `git grep -n "PATCH:" -- 'smali*' res AndroidManifest.xml` (in `app/`).
- Code is split over `smali/`, `smali_classes2/` (almost all app code), `smali_classes3/`.
- Build: `.\build.ps1` (→ `dist\todo-patched.apk`), `-Install` to adb install, `-Clean` to ignore
  apktool's `build/` cache. Signing key `todo-release.jks` + `keystore.pass` (gitignored, must be backed up).
  apksigner is run as `java -jar build-tools\<newest>\lib\apksigner.jar` (the .bat may pick an old Java).
- **Bigger patches in Java:** `patches-src/src/com/harteex/todos/*.java`, compiled against compile-only stubs
  of the app classes (`patches-src/stubs/`, obfuscated 2.178 names; member names/types must match the smali
  exactly, fields the helper uses must be made public in smali). `.\scripts\build-java-patches.ps1`
  (javac → d8 → apktool) writes `app/smali_classes3/com/harteex/todos/*.smali`: never hand-edit those, run
  the script before `.\build.ps1`. The smali only calls a static helper method (`# PATCH:` hook).
  build-tools 28's d8 crashes on anonymous classes nested in anonymous classes: use named nested classes.
- Tools: `.tools/apktool_3.0.3.jar` (downloaded by setup). jadx sometimes prefixes packages (`p195m7/`);
  find classes there by `compiled from: Foo.kt`.
- Smali files are **CRLF**, and so is `patches/app.patch` (`-text` in `.gitattributes`). Git Bash `sed -i`
  silently converts them to LF (whole-file diffs). Use the Edit tool, or `perl -pi.bak` with `\r\n` in
  inserted lines (then delete the `*.bak` files). Don't put backticks in bash heredocs either (they execute).
- Smali register reuse differs between versions: before inserting code, check which registers are live
  (a wide value takes two registers, e.g. `move-result-wide v0` also clobbers `v1`).
- SDK: `%LOCALAPPDATA%\Android\Sdk` (adb not on PATH: `platform-tools\adb.exe`). The new cmdline-tools
  sdkmanager takes packages with slashes: `system-images/android-34/google_apis/x86_64`. Use a google_apis
  emulator image (rootable, needed for mitm). The app is arm64-only and relies on ARM translation.

Class names in brackets below are from the older 2.143 beta that the first patches were made on.
Paths are inside `app/`.

## Class map, 2.178 (app code in `smali_classes2/com/microsoft/todos/` unless noted; [2.143 name])

### Sync API (`syncnetgsw/`)
| Class | Role |
|---|---|
| `y4` NetConfigFactory [`X1`] | `f(UserInfo)`: base URL for all sync APIs. **Patched** to `https://server.invalid/todob2/api/v1/` → `Server.forUser` |
| `uo/e` TaskFabricEndpointFetcher [`rb/e`] | autodiscovery (`X-AnchorMailbox`, `ExpirableEndpoint`), bypassed by the patch above |
| `xp/q0` FlightConstant [`Ub/D`] (smali_classes3) | flight constants; default `https://substrate.office.com/todob2` + `api/v1` |
| `f5`, `e5`, `h5` [`e2`, `d2`, `g2`] | Retrofit / realtime / URL factories |
| `k5` SSLSocketFactoryFactory [`j2`] | cert pinning via Intune `MAMCertificatePinningManager` (no problem so far) |
| `e4` tasks, `r0` folders, `n3` steps, `g3` settings, `k1` folder groups [`D1`,`Q`,`n1`,`g1`,`k0`] | core Retrofit APIs |
| `GswCapabilitiesApi`, `GswFolderSharingApi` | capabilities, sharing/invitations |
| `k0` files, `z` assignments, `y1` linked entities, `t` activities, `u3` suggestions, `w2` push, `r1` Wunderlist import | secondary APIs |
| `*JsonAdapter` | Moshi JSON adapters = wire format field names |
| `sync/` | WorkManager sync workers (BackgroundSync, FolderFullSync, Relogin…) |

Delta sync: `Prefer: odata.track-changes`; errors `SyncStateInvalid` / `SyncStateNotFound`.

### Auth (`auth/`)
| Class | Role |
|---|---|
| `b0` AuthModule [`B`] | DI module; picks OneAuth (`u3`) vs WebView MSA (`s`) via `og/y0`; token Retrofit base (~l.892, **patched** to `https://server.invalid/auth/`) |
| `b0$a` [`B$a`] | MSA config (`x2`): client_id, secret, redirect `oauth20_desktop.srf` (**patched**), scopes |
| `og/y0` OneAuthMigrationManager [`m7/y`] | use-OneAuth flag, from `xp/n0.w0()` |
| `xp/n0` FeatureFlagUtils [`Ub/B`] (smali_classes3) | `w0()` = OneAuth flag, **patched** to `false`; `N0()` = task autosuggest (`ecs_task_autosuggest_enabled`), **patched** to `true`. Flags default to `xp/p` build checks (true only in MS internal builds) since ECS is gone |
| `MsaSignInActivity` | WebView login; builds `oauth20_authorize.srf` URL (**patched**, 5 strings) |
| `MsaSignInActivity$b` [`$a`] | WebViewClient; detects redirect via lowercase `startsWith` (**patched**), reads `code` |
| `z2` / `z2$a` MsaRefreshTokenApi [`W0`] | token API `oauth20_token.srf` / response `access_token, refresh_token, user_id` |
| `o6` UserProfileApi [`m2`] | profile API `profile/v1.0/me/profile` / Graph-style `me` |
| `p6` UserProfileApiFactory [`n2`] | profile bases graph/substrate (~l.203/211, **both patched** to `https://server.invalid/`) |
| `c7` UserProfileProvider [`A2`] | fetches profile |
| `s` ApiMsaAuthServiceProvider | legacy MSA provider; `p()` = refresh grant, **patched** with the 60 s refresh throttle |
| `d1` AuthServiceProviderException [`e0`] | `d1$e` = re-login needed, `d1$f` = temporary |
| `u3` OneAuthMsaServiceProvider [`o1`], `oneauth/OneAuthMigrationWorker` | OneAuth path (off) |
| `v2` MsaAuthProvider [`S0`] | auth + token provider |
| `e` AadAuthProvider | work/school (AAD) path, unused |
| `y` AuthController | sign-in completion, current user |
| `m6` UserManager [`k2`] | stores `UserInfo` list in prefs |
| `a4`, `j6`, `m6`, `y5` | avatar URL template (**patched** from storage.live.com to `https://server.invalid/avatar/%s`) |
| `UserInfo`, `UserInfo$b` | account model; provider enum MSA/AAD |
| `t5` SsoSignInPerformer [`T1`] | sign-in account picker; `I0()` (accounts from other apps via TokenShare) **patched** to always return none |
| `u1` EmailHrdApi [`u0`] | home-realm discovery `getidp` (skipped by the `onboarding/h` patch) |
| `license/*` | license checks against Graph (not seen with MSA) |
| `rk/o` AuthInterceptorFactory → `rk/n` [`p9/g`→`p9/f`] | adds Bearer token to sync requests (`rk/w` base) |
| `rk/u`→`rk/t` avatar, `rk/j0` Graph interceptor [`p9/k`,`p9/j`,`p9/y`] | other interceptors |

### Onboarding / UI
| Class | Role |
|---|---|
| `onboarding/StartActivity`, `onboarding/f` (StartActivityPresenter) | launch / sign-in routing |
| `onboarding/SignInFragment` | sign-in screen; `G5()` **patched** to keep the sign-up link (`signup_button`, binding `th/q2.e`) hidden |
| `onboarding/h` | sign-in performer; `e()` **patched** to skip `getidp` and go to MSA (`b(4)`) |
| `files/FileDownloadService` | attachment downloads (substrate.office.com) |

### Other patched spots
| Class | Patch |
|---|---|
| `jg/e` AriaTracker [`h7/e`] | `b()` log / `c()` resume → no-ops (no telemetry) |
| `yj/d` ProductionFlavorHelper [beta: `W8/a`] | `g()` → no AppCenter crash reporting |
| Clear completed tasks (`patches-src/.../ClearCompleted.java`) | hooks: `ui/ToolbarMain` `C()` after menu inflate + `D()` on list switch (smali_classes3), `ui/TodoMainActivity.onOptionsItemSelected` first; fields made public: `nj/j0` DeleteTasksUseCase `a`,`b`, `vo/p0.b`, `ui/actionmode/TasksActionMode.x`; menu item `action_clear_completed` in `res/menu/tasks_view_menu.xml`, strings `clear_completed_*` (en, sv) |
| Server per account (`patches-src/.../Server.java`) | init in `eg/v0.onMAMCreate`; `auth/m6` UserManager: `P()` saved, `x()` removed, `o()` + `onboarding/f.b0()` re-login, `O()` avatar; `SignInFragment.J5` checks the `server_edit_text` field (`res/layout/sign_in_view.xml`, strings `server_*`); URLs: `y4.f`, `p6.d`, `j6.i`, `MsaSignInActivity`(+`$b`), `b0$a`; token client `b0.w` interceptor + `s.p` names the account before a refresh. Prefs file `selfhost_servers` |
| `smali/.../ecs/ECSClient` | remote config URL → `https://server.invalid/ecs/config/v1/` (never resolves) |
| `smali_classes3/com/microsoft/tokenshare/RemoteTokenShareConfiguration` | `l()` → returns at once: no `oneclient.sfx.ms` download, bundled `assets/ts_configuration.jwt` is used |
| `xj/o` FileHelper, `xp/n` CommonUtils (smali_classes3), Intune `AppUtils` | hard-coded package name → `com.harteex.todos` |
| `AndroidManifest.xml`, `res/xml/shortcuts.xml` | package, provider authorities, DYNAMIC_RECEIVER permission, shortcut targets; `TokenSharingService` disabled (other apps can't ask for our account/refresh token) |
| Sharing links, `AndroidManifest.xml` `DeepLinkActivity` | extra intent filter `todo-selfhost://sharing` (the server's `/sharing` page button). No code change: `DeepLinkActivity.M0` only checks the host `sharing`, `deeplinks`→`TodoMainActivity`→ join dialog, `em/d` (SharingTokenUtils) reads `InvitationToken`. `mg/y` (only a telemetry event) still assumes Microsoft's link |

### Other Microsoft hosts
None seen in traffic any more (2026-11-30: only our own server besides Google). Still in the code but
not called in practice: `graph.microsoft.com`, `outlook.office.com` (avatars), Firebase/FCM push
(`notification/TodoFirebaseMessagingService`, talks to Google), Intune MAM.
React Native bundle: `assets/index.android.bundle`.
Find all hosts: `git grep -hoE '"https?://[^"]+"' -- 'smali*' | sort | uniq -c | sort -rn`.

### Manifest
No `networkSecurityConfig`; `usesCleartextTraffic="false"`. targetSdk 36.
