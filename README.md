# To Do self-hosted

Patches for the **Microsoft To Do Android app** that make it sync with your own server instead of
Microsoft's, plus that server (`server/`, .NET 10 / ASP.NET Core / SQLite).

**Not affiliated with or endorsed by Microsoft.** This repository contains no Microsoft code: only a patch
set, our own Java helper classes and the server. You need to supply the original APK yourself, and the
build output is only for your own use. Please don't redistribute patched APKs.

What the patched app does:
- asks for your server's address at sign-in (stored per account, several accounts on different servers
  work), and signs in with username and password against that server;
- syncs lists, tasks, steps, notes, settings and list groups with it, with realtime updates between devices;
- shares lists between users on the same server by invitation link (the app's own sharing screens; the
  link opens a page on your server with an "Open in To Do" button);
- sends nothing to Microsoft: no telemetry, crash reporting, remote config or Microsoft sign-in;
- installs as `com.harteex.todos`, next to the official app;
- small extras: "Clear completed tasks" in a list's menu, task autosuggest turned on.

Not supported (yet): file attachments, linked entities, importing data from a Microsoft account, sharing
with users on another server.

This is a hobby project. The server hasn't had a security review yet: keep it behind HTTPS, use strong
passwords, and keep backups.

## Requirements

Windows with PowerShell 5.1+ (the scripts are PowerShell), and on PATH:
- **JDK 17+** (`java`, `javac`, `keytool`), **git**
- **Android SDK** in `%LOCALAPPDATA%\Android\Sdk` with `build-tools;28.0.3` (its d8 compiles the helper
  classes), `platforms;android-28`, a newer build-tools (zipalign, apksigner) and `platform-tools` (adb)
- **.NET 10 SDK** for the server

## The APK

The patches are for exactly **Microsoft To Do 2.178.1030.02, arm64-v8a**:

```
Microsoft-To-Do-Lists-Tasks-2.178.1030.02-arm64-v8a.apk
SHA-256 fc1a794f4f196f07b78c97cb33e2f249898fd2eea84dfe27f0abf870bfed1c36
```

The setup script checks this hash and refuses any other file.

## Build the app

```powershell
.\scripts\setup.ps1 -Apk <path to the APK>   # decodes it into app\, applies the patches
.\build.ps1                                   # -> dist\todo-patched.apk
.\build.ps1 -Install                          # ... and adb install it
```

`setup.ps1` downloads apktool 3.0.3 into `.tools\` (checked by SHA-256), decodes the APK into `app\`
(ignored by git, it's Microsoft's code), makes `app\` its own git repository with a `baseline` tag, applies
`patches\app.patch`, compiles `patches-src\` into smali and commits that as "Patches".

On its first run `build.ps1` creates a signing key, `todo-release.jks` + `keystore.pass` (ignored by git).
**Back them up:** an update signed with another key can't be installed over the old one, and uninstalling
loses the app's local data.

## Run the server

See [server/README.md](server/README.md): configuration, creating users, backups, running behind a
TLS-terminating reverse proxy or IIS. The app only accepts `https://` servers with a certificate it trusts.

## Changing the patches

- Edit the smali in `app\` (see [CLAUDE.md](CLAUDE.md) for where things are), bigger changes in Java under
  `patches-src\src\` (then `.\scripts\build-java-patches.ps1`).
- `.\scripts\export-patch.ps1` writes everything in `app\` that differs from `baseline` (except the
  generated helper smali) back to `patches\app.patch`. Commit that and the Java sources.
- The wire protocol between app and server is described in [docs/protocol.md](docs/protocol.md).
- `scripts\mitm_local_server.py` + `scripts\mitm-setup.ps1`: run the real app on an emulator against a
  local server (see server/README.md, "Testing with the app against a local server").

## License

MIT, see [LICENSE](LICENSE). It covers the contents of this repository (patch set, helper classes, scripts,
server), not the Microsoft To Do app the patches are applied to.
