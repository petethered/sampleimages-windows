# windows/CLAUDE.md

**Capture for Windows**: a tray app that does for Windows what `mac/` does for the Mac. Every screenshot and copied image becomes a link that a remote Claude session (over SSH) can fetch, and the tray flyout shows recent captures. It talks to the same live API (api.sampleimages.com) and the same web app (sampleimages.com, formerly capture.sampleimages.com) as the Mac app. People see it as **SampleImages** since 1.0.1; the code, data folder and package ID keep the name Capture (`docs/API-CHANGES.md` item 4).

You are probably an agent on a Windows PC with this repo cloned. Read these first, in order:

1. This file.
2. `windows/docs/SPEC.md`: what to build for v1, and what's out.
3. `windows/docs/BEHAVIOR.md`: what the Mac app does, as a platform-neutral spec. The Windows app matches it unless SPEC.md says otherwise.
4. `windows/docs/API.md`: the API as a desktop client uses it.
5. `windows/docs/PORTING.md`: which Mac files and tests map to which Windows projects, and the test checklist.
6. `windows/docs/DESIGN.md`: the flyout and settings design (tokens, layout, copy).
7. `windows/docs/SETUP.md`: machine setup. Run `windows\bin\setup.ps1` before anything else.
8. `windows/docs/SIGNING.md`: code signing (Azure Artifact Signing, `bin\sign.ps1`), needed from Phase 5.

Background: the root `CLAUDE.md`, the design spec `docs/specs/2026-12-14-capture-design.md`, and `mac/CLAUDE.md`, which explains *why* the Mac app does things.

## Status

Phases 0–1 are built (2026-12-14): `docs/plans/2026-12-14-capture-windows.md`, verified live with test@example.com. Phase 2 (browser addresses, OCR, editable excluded apps) is built: `docs/plans/2026-12-14-capture-windows-phase2.md`. Phase 3 (live updates from other devices) is built (`...-phase3.md`) and verified live with test@example.com: a capture from another device appears in about 5 s, a delete in under a second. Phase 4 (Ctrl+Shift+4 opens Snipping Tool; Shortcut tab) is built (`...-phase4.md`); Pete pressed the real shortcut in his manual check. Phase 6 (drops onto the flyout) is built (`...-phase6.md`); Pete checked a real drag in his manual check. Phase 5 (signed release, updates, Share target; `...-phase5.md`) is built and verified on this PC (2026-12-15): a signed 1.0.0 built with every file signed by MEEZER LLC, installed, and shared to from Snipping Tool and Explorer. 1.0.0 is live; 1.0.1 (the SampleImages rebrand, `docs/API-CHANGES.md` item 4) is live; 1.0.2 (share target hardening, item 5) is live, after an update from 1.0.1 and shares with the app running and closed were checked on this PC. 1.0.3 (Settings and the tray window follow the Windows theme, item 6) is live. 1.0.4 (the structural refactors, item 7; no visible change) is handed off, installed on this PC and checked by Pete. 1.0.5 (the share flyout icon, item 8) is handed off and supersedes it. Rulings are in the git-ignored ledgers under `.superpowers/sdd/`; `git log` is the record. Pete did the manual checks (Ctrl+Shift+4, drag onto the flyout, Win+PrtScn, offline, sleep, Task Manager) on 2026-12-15, and they passed.

## Decisions (confirmed with Pete, 2026-12-14)

| # | Question | Answer |
|---|---|---|
| 1 | Is Windows a goal now? | Yes |
| 2 | C# / WPF, or Tauri? | C# on .NET 10, WPF, H.NotifyIcon |
| 3 | Image tags on Windows? | None in v1 (`tags: []`) |
| 4 | What does Ctrl+Shift+4 do? | Opens Snipping Tool (`ms-screenclip:`); our own overlay is out of v1 |
| 5 | Signing | Azure Artifact Signing for MEEZER LLC (account `meezer-signing`, profile `meezer-public-cert`). See `docs/SIGNING.md`. |
| 6 | Architectures | x64 + ARM64 |
| 7 | Device platform | Add a `platform` field on the API (made from the Mac session) |
| — | Screenshots folder "Auto" | Watch whenever the folder exists |
| — | Which folder files count | Any new file with an image extension |
| — | `tooLarge` copy | "Too large to upload (25 MB limit).", as on the Mac |

Tests run on Microsoft.Testing.Platform (opted in by `windows/global.json`), so run `dotnet test` from `windows\`.

## Stack (unless decision 2 changes it)

- **.NET 10** (LTS), C# 14, nullable on, warnings as errors.
- **WPF** for UI.
- **H.NotifyIcon.Wpf** for the tray icon.
- **CommunityToolkit.Mvvm** for view models.
- **Velopack** for the installer and updates (Phase 5).
- **xUnit v3** for tests.
- Imaging through WPF's built-in WIC (`System.Windows.Media.Imaging`): no ImageSharp, which has a commercial licence.
- OCR through `Windows.Media.Ocr` (WinRT, via the `net10.0-windows10.0.19041.0` TFM).
- Check every package version on NuGet when you add it. Versions in these docs are what was current in Dec 2026 **(verify)**.

## Layout

```
windows/
  Capture.slnx
  Directory.Build.props        # net10.0, nullable, TreatWarningsAsErrors, LangVersion latest
  src/Capture.Core/            # net10.0, NO Windows APIs: API client, models, multipart, upload queue,
                               # local store, link policy, AI paste formatter, SSE parser, realtime rules,
                               # clipboard-filter decisions. Builds and tests on any OS.
    Engine/                    # CaptureEngine, the façade, over DropBatcher, LinkCopier and RemoteSync
                               # (they share its state and its one lock through IEngineContext)
  src/Capture.Shared/          # library (namespace stays Capture.App.Platform): what both exes run (data folder, log file, share inbox, pipe
                               # handoff, breakaway start). No manifest, so no package identity.
  src/Capture.Share/           # the Share target exe (carries the package identity; see Releasing)
  src/Capture.App/             # net10.0-windows10.0.19041.0, WPF exe: tray, flyout, settings, HUD,
                               # clipboard listener, Screenshots-folder watcher, hotkey, OCR, context,
                               # token store (DPAPI / Credential Manager), launch at login.
    Model/                     # AppModel, built from AppServices (Core, Inputs, Background), over
                               # AccountSession, RealtimeRunner and SnipCoordinator (via IAppModelState)
  tests/Capture.Core.Tests/    # xUnit v3, ports of mac/Tests/CaptureCoreTests (see PORTING.md)
  tests/Capture.App.Tests/     # net10.0-windows: the OS adapters behind their interfaces
  tests/Capture.TestSupport/   # library: what both test projects share: fakes (one per file), fixtures,
                               # TempFolder, EngineHarness. Fakes only one project uses are in its own Fakes/.
  bin/                         # setup, check, sign, release (+ their libs and tests), live-cleanup
  packaging/                   # the share package's manifest and assets
  ci/windows.yml               # the public repo's CI; the private repo runs .github/workflows/windows.yml (keep them in step)
  docs/
```

Keep `Capture.Core` free of Windows APIs. Each OS-bound piece goes behind an interface in Core (`IClipboardSource`, `IClipboardWriter`, `IScreenshotFolder`, `IContextReader`, `IImageNormalizer`, `IImageAnalyzer`, `ITokenStore`, `ILoginItem`; time is .NET's `TimeProvider`) and is implemented in App. That mirrors the Mac's CaptureCore/Capture split, so Core's tests are ports of the Swift tests.

No project compiles another project's files. Code both exes need goes in `Capture.Shared`; helpers both test projects need go in `Capture.TestSupport`. `App.xaml.cs` is the composition root: it builds the real `AppServices`, and tests build theirs with `TestServices.Build`. A service that can be missing (hotkey, Snipping Tool launcher, realtime, updates) is passed as `null` on purpose; there are no defaults.

## Commands (from the repo root, PowerShell 7)

```powershell
windows\bin\setup.ps1             # check the machine (add -Install to winget-install what's missing) → SUMMARY
windows\bin\check.ps1             # build Release + run all tests + the privacy log check → SUMMARY
windows\bin\check.ps1 -Filter Multipart   # one test class
windows\bin\sign.ps1 <files>              # sign with MEEZER LLC's certificate and verify (docs/SIGNING.md)
windows\bin\release.ps1 -Notes "…"        # build, sign and hand off a release (see Releasing)
dotnet run --project windows\src\Capture.App   # run the app
```

`dotnet test` on `Capture.Core.Tests` also works on a Mac or Linux with the .NET 10 SDK, which helps when Pete's Mac session reviews your work.

## Rules

- **This folder is published** as the public repo sampleimages-windows at each release (root CLAUDE.md, "Public repos"). Every commit must pass `bin/public-scan.sh . --tree-only windows` from the repo root: no account addresses, hostnames, keys, home paths or private names. Private values go in `credentials/`.
These carry over from the rest of the repo, and they are not optional.

- **Test only with the test account** in `credentials\capture-test-account.txt` (its address and password), which Pete copies to you by hand (see SETUP.md). **Never use a personal account.** Delete the test captures you create, and sign the test device out when you're done. Don't touch captures you didn't create.
- **Never log the device token, OCR text, window titles or URLs.** Log through the `Log` wrapper (Phase 0), which redacts by default. `check.ps1` fails on logging calls that pass those values.
- **Never move, rename, modify or delete files in the user's Screenshots folder.** Read them, never change them.
- **Secrets** go in the gitignored `credentials\` folder at the repo root, never in the repo, in logs or in an environment variable checked into CI config. Signing secrets go in GitHub Actions secrets.
- **Commits** have a subject and body only, with no AI attribution (no `Co-Authored-By`, no "Generated with" footer). Work on `main` unless Pete says otherwise.
- **Scripts are verbose:**
  - cyan for progress, green for success, yellow for warnings, red for errors (helpers in `bin\lib.ps1`);
  - per-item progress and counts;
  - they end with `===== SUMMARY (paste back to Claude) =====` and plain lines with no colour codes.
- **No server access from Windows.** The API, the web app and the server are changed from Pete's Mac session, which has the SSH key and the server-side test setup. Both API changes Windows needed are live (`docs/API-CHANGES.md`):
  - `GET /api/realtime/token?client=windows`;
  - the device `platform` field (decision 7): sign-in sends `"platform": "windows"`.
  Any further API change is written up in `docs/API-CHANGES.md` for the Mac session. Don't edit `api/` yourself.
- **Don't touch** the shared nginx config, the Bunny CDN zone or the sampleimages.com catalog site.
- **Process:**
  - Pete reviews each plan before it's built.
  - Execute natively with TDD (test first, watch it fail).
  - At the end of a plan, run one review pass: architecture, design-consistency and naming agents in parallel, REPORT ONLY. Check their findings against the code yourself, then apply them in one pass.
- **Anything waiting on Pete** goes at the end of your reply in a `> ⚠️ **WAITING ON YOUR GO**` block.
- **User-facing copy** is plain language that says what to do next, and matches the Mac's strings (BEHAVIOR.md) except where Windows needs different words ("tray" vs "menu bar", Ctrl vs ⌘).

## Windows facts to design around

From the feasibility report; check them on the real machine.

- **Win11 hides new tray icons in the overflow.** First run must tell the user to pin it, with a picture.
- **Tray icons aren't drop targets.** Drops go on the open flyout, plus a Send To → SampleImages shortcut (later phase).
- **Clipboard:**
  - `AddClipboardFormatListener` → `WM_CLIPBOARDUPDATE`, so there's no polling.
  - Other apps hold the clipboard open, so retry reads.
  - Prefer the `PNG` format, then `CF_DIBV5` / `CF_DIB`. DIBs are bottom-up and often carry a junk alpha channel.
  - `CF_HDROP` means copied files.
- **Do-not-record markers:** `ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory`=0, `CanUploadToCloudClipboard`=0. Password managers set them.
- **Screenshots:**
  - Win+PrtScn saves to `FOLDERID_Screenshots`, which OneDrive can redirect.
  - Snipping Tool both copies and (on Win11) auto-saves, so **one snip arrives twice**: the pixel-hash dedupe must catch it, with a test.
  - Use `kind=screenshot` when the clipboard owner is the Snipping Tool process or the file came from the Screenshots folder **(verify the process names)**.
- **No Screen Recording or Automation permission exists.** The foreground window title is free (`GetForegroundWindow` / `GetWindowText`). Browser addresses need UI Automation: best effort, with a timeout and a setting to turn it off.
- **OCR** covers only installed language packs. Very tall images must be split into tiles. Show the installed OCR languages in Settings.
- **Token storage:** Credential Manager or DPAPI (CurrentUser). That's weaker than the Keychain, but it's the platform norm.
- **Launch at login:** `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. The user can disable it in Task Manager (`StartupApproved`), so read the state back.
- **SmartScreen** warns on new signers until reputation builds, even with a signed build.

## Releasing

One command, from a clean, pushed `main`. Bump `windows/VERSION` (x.y.z), commit, push, then:

```powershell
windows\bin\release.ps1 -Notes "What changed"              # build, sign, verify, hand off
windows\bin\release.ps1 -Notes "…" -NoHandOff              # everything except the GitHub release
windows\bin\release.ps1 -DryRun                            # unsigned packaging check; never publish its output
```

What it does:
1. **Checks:**
   - the tools (Windows SDK `makeappx`/`makepri`/`signtool`, `vpk` from `windows\dotnet-tools.json`, the Artifact Signing dlib);
   - `az account show` and `gh auth status`;
   - a clean, pushed `main`;
   - `VERSION` above the live `https://sampleimages.com/download/latest-windows.json`. A missing file needs `-FirstRelease`; an unreadable one stops the release.
2. **For x64 and ARM64:**
   - `dotnet publish`, self-contained (.NET bundled, as Pete chose on 2026-12-15);
   - index the share package's logos (`packaging\share`, rendered by `AppIconArtTests` with `CAPTURE_WRITE_ICON=1`) into `resources.pri` with `makepri`, then pack it with `makeappx`. The share flyout needs the target-size logos, and it finds them only through `resources.pri`;
   - publish `Capture.Share` (the share target) and `Capture.App` into one folder; sign `Capture.exe`, `Capture.dll`, `Capture.Core.dll`, `Capture.Shared.dll`, `Capture.Share.exe`, `Capture.Share.dll` and `Capture.Share.msix` with `sign.ps1`;
   - `vpk pack`: packId `com.meezer.capturesampleimages`, channel `win-<arch>`, a Start menu shortcut only, no portable zip, `--signParams` with the same signtool arguments, so `Setup.exe`, `Update.exe` and Velopack's DLLs are signed too.
3. **Verifies** each of our files and both installers: `signtool verify /pa`, plus the signer must be MEEZER LLC (`Get-Signer` in `lib.ps1`).
4. **Writes** `latest-windows.json` into `windows\release\<version>\` (git-ignored).
5. **Hands off:** `gh release create windows-v<version>` on the private repo. The Mac session uploads the files to `/download/windows/` and the download page reads `latest-windows.json` (`docs/API-CHANGES.md` item 3). Handing off is what makes a release public, so ask Pete first.

`release-lib.ps1` holds the version gate, `latest-windows.json` and the signature check. `test-release.ps1` tests them, and `check.ps1` runs it.

**In the app:**
- `Program.Main` runs Velopack's hooks first.
- Install and update register the share package (`Platform\ShareRegistration.cs`), with the install folder as its external location.
- Uninstall turns off launch at login and removes the package, and keeps `%LOCALAPPDATA%\Capture\`.
- `UpdateChecker` checks the feed daily (Settings → General). A found update shows "SampleImages x is available." → Install… in the flyout.

**The share target** works only in an installed, signed copy: Windows accepts the share package only once it's signed, and its Publisher must match the certificate's subject exactly (`CN=MEEZER LLC, O=MEEZER LLC, L=Las Vegas, S=Nevada, C=US`, also in `src\Capture.Share\app.manifest`). Only `Capture.Share.exe` carries the package identity: Velopack runs its hooks as `Capture.exe`, and a hook with the identity couldn't re-register the package on update (the relaunch failed with 0x80073CF9; found updating 1.0.0 to 1.0.1). A share starts `Capture.Share.exe` with a `ShareOperation`:
1. It copies the images into `%LOCALAPPDATA%\Capture\share\<id>\`.
2. It hands the paths to the running app over a current-user pipe, or starts `Capture.exe --share` with the desktop-app breakaway policy (`Capture.Shared\BreakawayProcess.cs`), so the app isn't a child inside the package; it picks them up from the inbox without opening the flyout. If that fails too, a message says the share will upload next time. `Capture.exe` and the hooks log a loud error if they ever run with the package identity (`PackageIdentity`), and at start an installed copy re-registers the share package if it's missing or older than the app.
3. The running copy uploads them like a drop (no context), copies the links and deletes the copies.

This was verified live on 2026-12-15, from Snipping Tool and Explorer.

## Where data lives

- Captures, thumbnails and the upload queue: `%LOCALAPPDATA%\Capture\` (`records.json`, `images\`, `thumbs\`), the newest 50. Shares wait in `share\` until stored.
- The installed app: `%LOCALAPPDATA%\com.meezer.capturesampleimages\` (Velopack: `current\`, `Update.exe`), deleted on uninstall, which is why the packId isn't `Capture`. The share package registers under `C:\Program Files\WindowsApps\` with that folder as its external location. Use the same JSON shape as the Mac's `records.json` (BEHAVIOR.md).
- Settings: `%LOCALAPPDATA%\Capture\settings.json`.
- Device token: Credential Manager, target `com.meezer.capturesampleimages`, user `deviceToken`.
- Logs: `%LOCALAPPDATA%\Capture\logs\`, redacted, rolled daily, 7 days kept.
