# Building KPC Launcher

Use Windows and .NET SDK 8.0.423 or later. The app targets .NET 8; global.json
also permits newer SDKs. NuGet access is needed for restore. No private server,
game assets, or Steam credentials are needed to compile or run the tests.

```powershell
dotnet restore --configfile NuGet.Config
dotnet build -c Release --no-restore
dotnet run --project tests/SecurityTests.csproj -c Release
./Audit-Source.ps1
dotnet list package --vulnerable --include-transitive
```

Tests exercise the actual loopback HTTP listener with fragmented requests and a
simulated Valve verification service, account mismatches/switches at the downloader
boundary, completion paths, and archive integrity. They do not authenticate a real
Steam user or prove a real depot download.
Progress tests also exercise timed speed samples, pauses, stale logs, overlapping
transfers, preallocated files, and cancellation partway through copying a file.

Run bin/Release/net8.0-windows/win-x64/KpcLauncher.exe for a live check. On a new
installation, the browser must open Steam automatically. Complete authorization on
Valve's page, confirm the account matches, and check cancellation/retry/disconnect.
A real transfer additionally requires a Steam entitlement and disk space.

## Isolated test server

### The switch in the normal launcher

An account with a **permanent** tester code sees `Server: Normal | Test` in the title bar (Linux: a button under the
title). A temporary code, or no code, never sees it. The normal server answers who holds a permanent code
(`GET /auth/player/access`: `playtest` true and tier `team`); the test server checks the code again by itself, so the
switch grants nothing. Clicking it restarts the launcher on the other server, and the choice is kept for the next
start (`%LOCALAPPDATA%\KPCLauncher\server-choice.txt`, the word `test`; no file means normal). It is locked while the
launcher works, which includes the whole time the game runs. On TEST it always shows, so there is a way back.

Each server keeps its own profile and Steam sign-in, so the first switch asks for one Steam confirmation in the browser.
The preserved downloads are shared: a new TEST profile, or one still on its empty default folder, uses the normal profile's storage folder.
If the two servers need different merge versions, each switch needs `Rebuild game` first. An installed launcher
updates itself on both servers. `--test-server` below still works.

Pictures of the window without a sign-in or network: run the `tests/SecurityTests.csproj` program with
`--server-switch-preview <folder>`.

### A separate test build

Build a separate local executable with `./publish.ps1 -ExecutableOnly -ArtifactDirectory artifacts/test-server`,
then start it from PowerShell:

```powershell
& .\artifacts\test-server\publish\KpcLauncher.exe --test-server
```

The switch selects the fixed pinned operator endpoint `https://178.104.156.210:11209` and labels the window
`TEST SERVER`. The test server must authorize the account; the switch grants no access by itself. Settings,
Steam sessions, cached tools, runtime records, logs and game user settings are isolated under
`%LOCALAPPDATA%\KPCLauncher-Test`. Game storage defaults to `KPC Test Preservation`; the live profile is not
imported, except for its downloads folder (above). Sign in to Steam in this profile before Play.

The test build uses the same local gameplay ports as live, so close the other KPC game session before switching.
Omitting the switch selects live. A separate build does not apply launcher updates from the public feed; replace this
executable when a new test launcher is provided. This command creates no installer or public release.
The signed private runtime must also support the test endpoint; ordinary runtime/hook updates still come from
the selected server after authorization.

## Packaging

Windows:

```powershell
./publish.ps1 -Version 0.8.3
```

This builds the Windows launcher, Velopack update package/feed, and a graphical
folder-selecting setup program. The setup embeds the Windows installer and passes
the chosen destination as an argument. It does not include Linux support or a
portable ZIP. The application ID remains KPCLauncher for existing updater users.
`-ExecutableOnly` produces a local development executable, not a public download.

Linux (on Linux, with .NET 8 SDK, Python 3 for packaging, and desktop libraries):

```sh
dotnet run --project tests/Native/NativeTests.csproj -c Release
bash publish-linux.sh 0.8.3
```

The native Avalonia UI links the shared preservation, authorization and signed
package code, and supplies Linux Steam/process/keyring integration. `Worker/`
builds a separate self-contained Windows console worker used only for game tools
under Proton/Wine. `Installer/Linux/` embeds the native app and worker and installs
them into a user-selected directory with an applications-menu shortcut. No Python
or .NET installation is required by end users. Linux updates download the matching
Linux installer, verify GitHub's SHA-256 asset digest, and preselect the install root.

Both packaging scripts write the public assets to `artifacts/releases`. Linux
keeps isolated intermediate builds under `artifacts-linux-*`; Windows limits
cleanup to its validated build-output directories. Signing parameters apply to
Velopack's payload; the new setup wrapper is unsigned unless separately signed.
Never commit certificates, private keys, or credentials.

The release workflow runs both operating systems' tests, audits dependencies,
tests an actual Linux install into a path containing spaces/non-ASCII characters,
opens both Linux windows under Xvfb, and smoke-tests the game worker under Wine.
UI screenshots are retained as workflow artifacts. Neither synthetic tests nor
worker startup establish real Steam download or gameplay compatibility.

The tester signing **public** key in Assets/tester-signing-public.pem must be
included. The launcher contains the generic signed-package host only. The private
runtime, hooks, databases, code registers and signing private keys belong outside
the public launcher source. Do not copy private service artifacts into public
release assets. Changing the trust key or endpoint requires a launcher release;
routine private instruction updates do not. `Audit-Source.ps1` also refuses any
return of game-key acquisition, pak building or executable patching (retired in
0.8.0).

Matchmaking, player counts, host selection, TURN connections and game hooks live
in the server and signed private runtime. The public package host loads the current
managed worker and assets without interpreting a mission or peer roster. Extending
1v1 to team modes therefore belongs in those private components, within the existing
package format and worker entry point. It does not require embedding each mode in
the public launcher. Team modes still require implementation and live validation.

Keep the public worker interface, trust configuration and supported .NET runtime
compatible when publishing private updates. If one must change, use the signed
minimum-launcher-version requirement and publish a new launcher. A changed game
file layout uses a new merge version; runtime-only changes are received on Play.

The application ID remains KPCLauncher for updater compatibility. Development
builds do not apply Velopack updates; use an installed build to test that path.

## Release

Update RELEASE_VERSION to a new three-part version and push to main. Pushing
source does not build or publish a release. When a release is ready, select
**Actions → Build release → Run workflow** on the intended branch.
The manual workflow runs tests and the source audit, builds the installer, checks
NuGet advisories, creates checksums, and publishes the tag/assets from that exact
workflow commit. Existing published versions are never overwritten.

Public repository runs attach GitHub provenance; private runs skip it because
availability depends on the account plan. Release notes state which occurred.
Private repository runs create a draft for review. Private releases are available
only to people with the required GitHub access. The launcher uses an unauthenticated
update feed, so automatic updates require a public repository and a published release.

The updater and release links now target aloisakp/KPC-Project. Previously built
installers still contain their original updater URL; rebuilding this source creates
an installer that targets the new repository. Changing source does not migrate an
already installed executable or the old repository's release assets.

Windows downloads use steam.exe +download_depot and follow Steam's console/content logs.
Identity comes from Steam's active process and current connection log, cross-checked
with ActiveUser when present. Changes to Steam's formats require a new live check;
do not bypass the gate.

The manual **Steam recovery check** workflow downloads an anonymous Valve SDK depot
with native SteamCMD on an ephemeral Linux runner. It exercises completion after
the output directory is moved, retires only that depot's saved progress record,
and checks the fresh download against the first download's file checksums. It does
not publish a release or use a player account. Launcher regression tests separately
cover manifest-verified backup recovery and targeted progress-record retirement.

The manual **Linux export check** workflow runs `tests/linux-export-check.sh`, which you can
also run locally. It builds stand-in Windows programs for the game and the listener with
mingw, and a game worker that trusts only a key generated for that run, then exports a
character through a real Proton session: the launcher's runtime and worker host start the
stand-in game through Proton's Steam helper and the listener reads it from the game's memory.
The storage folder is placed below a mount point (`/dev/shm`), because Wine reports mount
points as reparse points. It also covers an account switch during capture, cancellation, a
listener that fails, and a link in place of the export folder. By default it downloads a
pinned, checksum-verified GE-Proton build and SteamCMD's native Steam client library; pass a
Proton directory from a Steam library (and optionally a `steamclient.so`) to check Valve's
Proton instead. It uses no Steam account, retail game, server or private package, and cannot
show that the private listener works with the real game.
