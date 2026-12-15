# Capture for Windows, Phase 5: signed release, updates and Share target. Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ship Capture for Windows as a signed per-user installer for x64 and ARM64. Installed copies update themselves, and Capture appears in Windows' Share window (Snipping Tool, Photos, Explorer), so a shared image is uploaded and its link copied.

**Architecture:**
- Velopack builds the installer and update packages. `windows\bin\release.ps1` builds both architectures, signs everything with MEEZER LLC's Azure Artifact Signing certificate, verifies the signatures, and writes the feed files.
- Windows can't reach the server, so the finished release is handed to the Mac session as a GitHub release on the private repo, and the Mac session puts it on capture.sampleimages.com.
- The Share target uses a signed "package with external location" (a sparse package). It contains no code and gives the installed `Capture.exe` a package identity plus a `windows.shareTarget` declaration. Velopack's install, update and uninstall hooks register and remove it.

**Tech Stack:** .NET 10 WPF, Velopack 1.2.161 (NuGet `Velopack`; the `vpk` dotnet tool at the same version), Windows SDK `makeappx.exe` / `signtool.exe`, `Windows.Management.Deployment.PackageManager` and `Windows.ApplicationModel.AppInstance` (WinRT via the existing 19041 TFM), Azure Artifact Signing (`windows/signing/metadata.json`).

**Spec:**
- `windows/docs/SPEC.md` item 13 (Release) and the Phases table;
- `windows/docs/SIGNING.md`;
- `windows/CLAUDE.md` ("Where data lives": the packId is `com.meezer.capturesampleimages`, never `Capture`);
- `mac/CLAUDE.md` "Releasing" (the Mac's checks, which Windows mirrors).

The Share target is new scope, added by Pete on 2026-12-15. SPEC.md gains an item for it in Task 6.

## Decisions this plan makes (Pete can overturn any in review)

| # | Decision | Why |
|---|---|---|
| A | **Self-contained** .NET 10 for each architecture, with no runtime prerequisite. | The installer never stops to install .NET. Velopack's delta updates keep later downloads small. |
| B | **One folder, two channels:** `https://capture.sampleimages.com/download/windows/`, with Velopack channels `win-x64` and `win-arm64` (`releases.win-x64.json`, …). An installed copy updates from its own channel. | It's one place for the Mac session to upload to, and an x64 machine can't pull ARM64 bits. |
| C | **`windows/VERSION`** holds the version (start at `1.0.0`). Every release bumps it, and `release.ps1` refuses a version that isn't above the live one. | Same rule as the Mac's `VERSION`. Velopack compares SemVer, so the Mac's commit-count build number isn't needed. |
| D | **Hand-off through a GitHub release** (`windows-v<version>`, on the private repo) holding every file under `windows/release/<version>/`. The Mac session downloads it with `gh`, uploads it to the server and probes it. | Windows has no server access (windows/CLAUDE.md). The other option, putting the server key on this PC, is Pete's call and breaks that rule. |
| E | **Updates like the Mac's:** a daily check (Settings → General → "Check for updates automatically", on by default). A found update shows a flyout notice, "Capture {version} is available." with **Install…**, which downloads it and restarts. "Check now…" says "Capture is up to date." in the HUD when there's nothing new. The hint reads "You're on Capture {version}." | It matches BEHAVIOR and the Mac strings, with no window of its own. |
| F | **What Share takes:** image files and bitmaps. Each image becomes a capture with source `dropped` and no context. Its link is copied, as for a drop of one item. | No new record source, so `records.json` stays the Mac's shape. A share is a drop in all but gesture. |
| G | **Share package identity:** Name `com.meezer.capturesampleimages`, display name "Capture", Publisher copied exactly from the signing certificate's subject. Task 4 reads the subject from a signed file; the publisher in the exe's embedded manifest must match it character for character. | Windows refuses an identity that doesn't match its signer. |
| H | **Dev builds aren't share targets.** Registration happens only in an installed copy, through Velopack's hooks. A dev run logs "share target: not installed" and carries on. | Registering an unsigned package needs Developer Mode, which is off on this PC. |

## Global Constraints

- Everything in the earlier Windows plans' Global Constraints still holds: TDD, `windows\bin\check.ps1` green before each commit, the privacy log check, test@example.com only, no edits to `api/`, `web/` or `mac/`, commits with a subject and body and no AI trailer, and `git pull --rebase` before every push.
- Velopack packId `com.meezer.capturesampleimages`. Data stays in `%LOCALAPPDATA%\Capture\`, which uninstall never deletes.
- Sign only our own binaries (`Capture.exe`, `Capture.dll`, `Capture.Core.dll`), the share package, `Setup.exe` and Velopack's update binaries. Third-party DLLs that are already signed stay as they are.
- Every signed file must pass `signtool verify /pa` and show **MEEZER LLC**, or the release stops.
- `release.ps1` ends with the SUMMARY block, and nothing is handed off unless every check passed.
- No secret in the repo, a log or CI config. The Azure sign-in is Pete's `az login`, and `gh` uses Pete's `gh auth login`.

## Review Focus

1. **Sharing while Capture isn't running.** Windows starts `Capture.exe` for the share. The user expects the image to upload and Capture to keep running in the tray: the sharing process becomes the running instance. Test: `ShareWhenNotRunningBecomesTheInstance` (Task 3).
2. **Sharing while Capture is running.** The second process must not bounce off the single-instance mutex and drop the image. It hands the files to the running copy and exits. Test: `ShareHandsFilesToTheRunningCopy` (Task 3).
3. **The shared file is temporary.** Snipping Tool's file can vanish once `ReportCompleted` is called. The image must be copied to `%LOCALAPPDATA%\Capture\share\` first, then deleted after ingest. Test: `SharedFilesAreCopiedBeforeCompleting` (Task 3).
4. **An update or uninstall while Capture runs.** Velopack stops the app. Uninstall must remove the Run key and the share package, and leave `%LOCALAPPDATA%\Capture\` alone. Test: `UninstallRemovesLoginItemAndSharePackageOnly` (Task 1).
5. **A release that's half signed, or not newer.** `release.ps1` must stop before the hand-off if any file fails `signtool verify`, or if the version isn't above the live `latest-windows.json`. Tests: `test-release.ps1` cases (Task 4).

---

### Task 1: Version, Velopack bootstrap and install hooks

**Files:**
- Create `windows/VERSION` (`1.0.0`);
- create `src/Capture.App/Program.cs` (custom `Main`);
- create `src/Capture.App/Platform/InstallHooks.cs`;
- modify `Directory.Build.props` (Version from VERSION), `Directory.Packages.props` (Velopack 1.2.161), `Capture.App.csproj` (`StartupObject`, `EnableDefaultApplicationDefinition` kept);
- test: `tests/Capture.App.Tests/InstallHooksTests.cs`.

**Interfaces:**
- Produces:
  - `interface IShareRegistration { Task RegisterAsync(string installDir); Task RemoveAsync(); }`;
  - `sealed class InstallHooks(IShareRegistration share, ILoginItem login)` with `Task AfterInstallAsync(string installDir)`, `Task AfterUpdateAsync(string installDir)` and `Task BeforeUninstallAsync()`;
  - `Program.Main(string[] args)`: runs `VelopackApp.Build()` with those hooks, then the share check (Task 3), then the WPF `App`.

- [ ] Tests:
  - `InstallRegistersTheSharePackage`;
  - `UpdateReRegistersTheSharePackage`;
  - `UninstallRemovesLoginItemAndSharePackageOnly` (a fake login item, a fake share registration, and a temp `%LOCALAPPDATA%\Capture` stand-in that survives);
  - `HookFailuresAreLoggedNotThrown` (a share registration that throws must not fail the install).
  Run with `check.ps1 -Filter InstallHooks` and watch them fail. Implement. Watch them pass.
- [ ] `VersionComesFromVersionFile`: the built assembly's informational version equals `windows/VERSION`'s text.
- [ ] Commit "Windows: Velopack bootstrap and install hooks".

### Task 2: Updates

**Files:**
- Create `src/Capture.Core/Updates/UpdateSchedule.cs` (the platform-free rules) and `src/Capture.App/Platform/VelopackUpdates.cs` (an `IUpdateSource` adapter over `UpdateManager` + `SimpleWebSource`, channel `win-{arch}`);
- modify `AppSettings` (`checkUpdates`, default true), `AppModel` (`AvailableVersion`, `CheckForUpdatesAsync(bool userAsked)`, `InstallUpdateAsync()`), `FlyoutViewModel` (notice), `SettingsViewModel` and `SettingsWindow.xaml` (General: toggle, "Check now…", hint);
- add `HudMessages.UpToDate` ("Capture is up to date.") and `HudMessages.UpdateFailed` ("Couldn't check for updates. Try again later.").

**Interfaces:**
- Produces:
  - `interface IUpdateSource { bool Installed { get; } string CurrentVersion { get; } Task<string?> NewerVersionAsync(CancellationToken ct); Task DownloadAndRestartAsync(CancellationToken ct); }`;
  - `UpdateSchedule.Due(DateTimeOffset? lastCheck, DateTimeOffset now)`: true when there's been no check yet, or the last was 24 h ago or more. `lastCheck` is kept in settings (`lastUpdateCheck`).

- [ ] Tests (Core): `UpdateScheduleTests` covers no check yet, 23 h and 24 h.
- [ ] Tests (App, with a `FakeUpdates`):
  - `DailyCheckSetsAvailableVersion`;
  - `NoCheckWhenSettingOff`;
  - `CheckNowSaysUpToDate` (HUD);
  - `CheckNowFailureSaysTryLater`;
  - `NotInstalledSkipsChecks` (dev builds never call the source);
  - `FlyoutShowsUpdateNoticeWithInstall` ("Capture 1.0.1 is available.", action "Install…" calls `DownloadAndRestartAsync`);
  - Settings: `UpdateHintShowsCurrentVersion`, plus `NotInstalledHint` ("Updates work in the installed app.").
  Fail, implement, pass.
- [ ] Commit "Windows: update checks and Install…".

### Task 3: Share target receiving

**Files:**
- Create `src/Capture.App/Platform/ShareReceiver.cs` (reads a `ShareOperation`), `src/Capture.App/Platform/ShareHandoff.cs` (a named pipe `\\.\pipe\com.meezer.capturesampleimages.share` carrying file paths, one per line) and `src/Capture.App/app.manifest` (adds the `<msix>` identity element, Decision G);
- modify `Program.cs` (the share check before the mutex) and `App.xaml.cs` (a pipe server; `IngestDropAsync` with `DropEntry.File`).

**Interfaces:**
- Consumes: `AppModel.IngestDropAsync(IReadOnlyList<DropEntry>)` (Phase 6).
- Produces:
  - `interface ISharedData { IReadOnlyList<string> FilePaths(); Task<byte[]?> BitmapPngAsync(); void ReportCompleted(); }`, with a WinRT adapter over `ShareOperation`;
  - `ShareReceiver.CollectAsync(ISharedData data, string shareDir)`, returning `IReadOnlyList<string>` of copied paths;
  - `ShareHandoff.TrySendAsync(paths)`, which returns false when nothing is listening;
  - `ShareHandoff.Listen(Action<IReadOnlyList<string>>)`.

- [ ] Tests:
  - `SharedFilesAreCopiedBeforeCompleting` (copies exist before `ReportCompleted`; only image extensions are kept);
  - `SharedBitmapBecomesAPng`;
  - `ShareHandsFilesToTheRunningCopy` (a pipe round-trip in one process);
  - `ShareWhenNotRunningBecomesTheInstance` (`TrySendAsync` false, so the paths go to the new App as start-up drops);
  - `CopiesAreDeletedAfterIngest`;
  - `PipeIgnoresPathsOutsideTheShareFolder` (the running copy accepts only paths under `%LOCALAPPDATA%\Capture\share\`, so another process can't make it upload arbitrary files).
  Fail, implement, pass.
- [ ] `ManifestIdentityMatchesSharePackage`: the publisher and name in `app.manifest` equal those in `windows/packaging/share/AppxManifest.xml` (Task 4).
- [ ] Commit "Windows: receive images from the Share window".

### Task 4: Share package, signing and `release.ps1`

**Files:**
- Create `windows/packaging/share/AppxManifest.xml`:
  - `uap10:AllowExternalContent`;
  - one `Application` with `Executable="Capture.exe"`, `uap10:TrustLevel="mediumIL"` and `uap10:RuntimeBehavior="win32App"`;
  - a `windows.shareTarget` for `Bitmap` and `StorageItems` with the image file types;
  - `MinVersion 10.0.19041.0`.
- Create the share package's logos `Square44x44Logo.png`, `Square150x150Logo.png` and `StoreLogo.png`, rendered from `AppIconArt` by a regenerate test like the .ico's.
- Create `src/Capture.App/Platform/ShareRegistration.cs` (`PackageManager.AddPackageByUriAsync` with `ExternalLocationUri` set to the install dir; `RemovePackageAsync` by family name).
- Create `windows/bin/release.ps1`, `windows/bin/release-lib.ps1` and `windows/bin/test-release.ps1`. `check.ps1` runs the last.

**Interfaces:**
- `release-lib.ps1` provides:
  - `Compare-Version($new, $live)`;
  - `Read-LiveVersion($json)`;
  - `New-LatestJson($version, $assets)`, which gives `{ "version", "publishedAt", "x64": {"url","size"}, "arm64": {"url","size"} }`;
  - `Test-AllSigned($files)`.

**`release.ps1 [-NoHandOff]` steps:**
1. **Checks:**
   - a clean, pushed `main`;
   - `windows/VERSION` above the live `https://capture.sampleimages.com/download/latest-windows.json`. If that file is missing, require `-FirstRelease`; if it can't be read, stop. This is the Mac's rule;
   - signtool, the dlib, `makeappx` and `vpk` are all found, and `az account show` succeeds.
2. For x64 and ARM64:
   - `dotnet publish` self-contained;
   - sign our three binaries with `sign.ps1`;
   - `makeappx pack /nv` the share package into the publish dir, and sign it;
   - `vpk pack --packId com.meezer.capturesampleimages --packVersion <VERSION> --channel win-<arch> --mainExe Capture.exe --icon AppIcon.ico --signParams "<same signtool args as sign.ps1>"`.
3. `signtool verify /pa` every `.exe`, `.dll` of ours and `.msix` in the output, plus `Setup.exe`. Stop on any failure.
4. Write `latest-windows.json` into `windows/release/<version>/` (git-ignored).
5. Unless `-NoHandOff`, `gh release create windows-v<version>` on the private repo with every file, then tag.
6. Print the SUMMARY, with files, sizes, signer and hand-off URL.

- [ ] `test-release.ps1` cases:
  - `newer version passes`, `same version stops`, `missing live file needs -FirstRelease`;
  - `latest json shape`;
  - `unsigned file stops the release` (`Test-AllSigned` over a fake verify result).
  Fail, implement, pass.
- [ ] **Signing smoke test (needs Pete's `az login`):** sign a scratch copy of `Capture.exe` with `sign.ps1`, read the certificate subject, and put it in `AppxManifest.xml` and `app.manifest` (Decision G). Ledger the exact subject.
- [ ] **Local release run:** `release.ps1 -NoHandOff`. Expected: SUMMARY `result: OK`, two `Setup.exe` files, and each verified with MEEZER LLC.
- [ ] **Live install check on this PC:**
  1. Quit the dev copy. Run the x64 `Setup.exe`.
  2. The app starts from `%LOCALAPPDATA%\com.meezer.capturesampleimages\current\`, signed in state intact (same data folder).
  3. Snipping Tool → Share lists **Capture**. Sharing a snip copies its link. Use test@example.com, then delete the capture.
  4. Uninstall from Settings → Apps. The Run key is gone, `Get-AppxPackage com.meezer.capturesampleimages` is empty, and `%LOCALAPPDATA%\Capture\` is untouched.
- [ ] Commit "Windows: share package and release script".

### Task 5: Hand-off to the Mac session

**Files:** modify `windows/docs/API-CHANGES.md`. Rename its heading to cover "API and hosting changes". Add a "Windows releases" section for the Mac session:
- download the `windows-v<version>` GitHub release;
- upload everything except `latest-windows.json` to `/download/windows/`, then `latest-windows.json` to `/download/`;
- cache headers: `releases.*.json`, `assets.*.json` and `latest-windows.json` no-cache; `*.nupkg` and `*Setup.exe` cached for good (names are versioned);
- probe the live files;
- the web download page reads `latest-windows.json` and offers the right installer by OS and architecture.

The Mac session writes that script and the web change. This task only documents them.
- [ ] Commit "Windows: release hand-off for the Mac session".

### Task 6: Docs and review

- [ ] `windows/CLAUDE.md`:
  - a Releasing section (one command, what it checks, Pete's prerequisites);
  - Status;
  - "Where data lives" (install dir).
- [ ] `SPEC.md`: item 13 points at this plan; new item 14 covers the Share target; "Out of v1" no longer lists MSIX. `SIGNING.md`: the real `--signParams` and the share package's signature. `PORTING.md`: Sparkle → Velopack rows.
- [ ] Review pass (architecture, design-consistency and naming agents, REPORT ONLY), then one fix pass, `check.ps1` green, push, and update the tracker.

## What only Pete can do

1. `winget install -e --id Microsoft.AzureCLI`, then **`az login`** with the account that has the signer role on `meezer-signing`. This blocks Task 4's signing steps.
2. `winget install -e --id GitHub.cli`, then **`gh auth login`**. This blocks Task 4's hand-off. `-NoHandOff` works without it.
3. Approve the first public release once the local run and the live install check pass. The hand-off and the Mac session's upload are what make it public.
4. Ask the Mac session to do Task 5's hosting and download-page work.
