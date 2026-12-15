# windows/CLAUDE.md

**Capture for Windows**: a tray app that does for Windows what `mac/` does for the Mac. Every screenshot and copied image becomes a link that a remote Claude session (over SSH) can fetch, and the tray flyout shows recent captures. It talks to the same live API (api.sampleimages.com) and the same web app (capture.sampleimages.com) as the Mac app.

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

Phases 0–1 are built (2026-12-14): `docs/plans/2026-12-14-capture-windows.md`, verified live with test@example.com. Phase 2 (browser addresses, OCR, editable excluded apps) is built: `docs/plans/2026-12-14-capture-windows-phase2.md`. Phase 3 (live updates from other devices) is built (`...-phase3.md`) and verified live with test@example.com: a capture from another device appears in about 5 s, a delete in under a second. Phase 4 (Ctrl+Shift+4 opens Snipping Tool; Shortcut tab) is built (`...-phase4.md`); pressing the real shortcut is left to Pete's manual check. Phase 6 (drops onto the flyout) is built (`...-phase6.md`); a real drag from Explorer and from a browser is left to Pete's manual check. Phase 5 (signed release, updates, Share target; `...-phase5.md`) is mostly built: Velopack install hooks, daily update checks with Install…, receiving shares, the share package, `bin\release.ps1` (proven unsigned with `-DryRun`, plus an install and uninstall on this PC) and the hand-off write-up (`docs/API-CHANGES.md` item 3). Signing, the first signed release and the live Share check wait on Pete installing the Azure CLI and the Artifact Signing client tools and running `az login` (and `gh auth login` for the hand-off). Rulings are in the git-ignored ledgers under `.superpowers/sdd/`; `git log` is the record. Still waiting on a person: the manual checks (Snipping Tool, Win+PrtScn, offline, sleep, Task Manager).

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

## Layout (to create in Phase 0)

```
windows/
  Capture.slnx
  Directory.Build.props        # net10.0, nullable, TreatWarningsAsErrors, LangVersion latest
  src/Capture.Core/            # net10.0, NO Windows APIs: API client, models, multipart, upload queue,
                               # local store, link policy, AI paste formatter, SSE parser, realtime rules,
                               # clipboard-filter decisions, engine orchestration. Builds and tests on any OS.
  src/Capture.App/             # net10.0-windows10.0.19041.0, WPF exe: tray, flyout, settings, HUD,
                               # clipboard listener, Screenshots-folder watcher, hotkey, OCR, context,
                               # token store (DPAPI / Credential Manager), launch at login.
  tests/Capture.Core.Tests/    # xUnit v3, ports of mac/Tests/CaptureCoreTests (see PORTING.md)
  tests/Capture.App.Tests/     # net10.0-windows: the OS adapters behind their interfaces
  bin/                         # setup.ps1, check.ps1, lib.ps1 (scripts, not build output)
  ci/windows.yml               # GitHub Actions template; copy to .github/workflows/ when the solution exists
  docs/
```

Keep `Capture.Core` free of Windows APIs. Each OS-bound piece goes behind an interface in Core (`IClipboardSource`, `IClipboardWriter`, `IScreenshotFolder`, `IContextReader`, `IImageNormalizer`, `IImageAnalyzer`, `ITokenStore`, `ILoginItem`; time is .NET's `TimeProvider`) and is implemented in App. That mirrors the Mac's CaptureCore/Capture split, so Core's tests are ports of the Swift tests.

## Commands (from the repo root, PowerShell 7)

```powershell
windows\bin\setup.ps1             # check the machine (add -Install to winget-install what's missing) → SUMMARY
windows\bin\check.ps1             # build Release + run all tests + the privacy log check → SUMMARY
windows\bin\check.ps1 -Filter Multipart   # one test class
windows\bin\sign.ps1 <files>              # sign with MEEZER LLC's certificate and verify (docs/SIGNING.md)
dotnet run --project windows\src\Capture.App   # run the app
```

`dotnet test` on `Capture.Core.Tests` also works on a Mac or Linux with the .NET 10 SDK, which helps when Pete's Mac session reviews your work.

## Rules

These carry over from the rest of the repo, and they are not optional.

- **Test only with test@example.com.** Its password is in `credentials\capture-test-account.txt`, which Pete copies to you by hand (see SETUP.md). **Never use Pete's own accounts** (user@example.com, user2@example.com). Delete the test captures you create, and sign the test device out when you're done. Don't touch captures you didn't create.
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
- **Tray icons aren't drop targets.** Drops go on the open flyout, plus a Send To → Capture shortcut (later phase).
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

## Where data lives

- Captures, thumbnails and the upload queue: `%LOCALAPPDATA%\Capture\`. **Phase 5:** Velopack installs to `%LOCALAPPDATA%\<packId>\` and deletes it on uninstall, so the packId must not be `Capture` (use `com.meezer.capturesampleimages`) (`records.json`, `images\`, `thumbs\`), the newest 50. Use the same JSON shape as the Mac's `records.json` (BEHAVIOR.md).
- Settings: `%LOCALAPPDATA%\Capture\settings.json`.
- Device token: Credential Manager, target `com.meezer.capturesampleimages`, user `deviceToken`.
- Logs: `%LOCALAPPDATA%\Capture\logs\`, redacted, rolled daily, 7 days kept.
