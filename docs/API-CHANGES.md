# API and hosting changes the Windows app needs

For Pete's Mac session, which has the server access and the integration-test setup. The Windows session doesn't edit `api/` or `web/` (windows/CLAUDE.md, "No server access"). Items 1 and 2 are API changes (both live). Item 3 is hosting for Windows releases and the download page (Phase 5).

Make them in `api/` and `web/` with the usual rules (bound `?` SQL in `$query`, `bin/check.sh --remote`, `bin/deploy.sh`), then tell the Windows session they're live.

> **Status (2026-12-14, Mac session): both changes are live.** Item 1 in `a1dee1b`, item 2 in `6b73a69` (API, migration 002 run on the live database) and `72c2ff6` (web Devices list). The Windows app can send `"platform": "windows"` and request `client=windows` tokens now.

## 1. Accept `client=windows` for realtime tokens (used by Phase 3)

**Why:** the Windows app listens for live updates as the Mac does. Today `GET /api/realtime/token?client=windows` gets 400 `invalidField` "client must be web or mac.".

**Change:**
- `api/controller/api/realtime/token.php`, lines 17–19: allow `'windows'` alongside `'web'` and `'mac'`. The error message becomes "client must be web, mac or windows.". The value already flows into the Ably `clientId` prefix (`windows-1a2b3c4d`), and the 300-an-hour limit is shared per account, so nothing else changes.
- `api/swagger.yaml`, line 285: add `windows` to the `client` enum.
- Header comment on line 9: `client=web|mac|windows`.

**Tests:** extend the realtime token integration test with a `client=windows` case that returns 200 and a token whose `clientId` starts with `windows-`, and keep the case where `client=linux` gets 400.

**Stopgap until it was live:** none; Phase 3 waited for it rather than pretending to be a Mac.

## 2. A device `platform` field (decision 7)

**Why:** a device token doesn't record what kind of device signed in. `POST /api/device` stores a blank or over-long name as **"Mac"** (`controller/api/device/POST.php`), so the web's Devices list can't tell a Mac from a PC except by name.

**Change:**
- **Database:** a migration adding `platform ENUM('mac','windows') NOT NULL DEFAULT 'mac'` to `deviceToken`, after `name`. Every existing row is a Mac, so the default is right for them. Update `database/schema.sql` and `DATABASE.md` (`deviceToken` table).
- **`POST /api/device`:** read an optional `platform` (`mac` | `windows`; missing → `mac`, anything else → 400 `invalidField` "platform must be mac or windows."). Store it via `Auth::issueDeviceToken($user, $name, $platform)`. A blank name falls back to `"Mac"` for `mac` and `"Windows PC"` for `windows`.
- **`GET /api/device`:** each entry gains `platform`. `Auth::listDevices` returns it, and its PHPDoc array shape gains `platform: 'mac'|'windows'`.
- **swagger.yaml:** the `POST /api/device` body and the device list item gain `platform`.
- **Web:** `web/src/settings/DevicesSection.tsx` shows the platform with each device (for example a small "Mac" / "Windows" label before the name), with `endpoints.ts` types updated and a test in `SettingsPage.test.tsx`.
- **Mac app (optional):** send `"platform": "mac"` from `APIClient.signIn`. It isn't required, since a missing value means `mac`.

**Tests:** integration tests for `platform: "windows"` stored and listed, a missing platform listed as `mac`, a blank name with `windows` stored as "Windows PC", and a bad value → 400.

**Stopgap until it's live:** the Windows app sends the name `Windows · <machine name>` (cut to 100 UTF-8 bytes), so the device reads correctly on the web today. It starts sending `"platform": "windows"` once this ships. The server ignores unknown fields until then, so sending it early would also be harmless.

## 3. Windows releases on capture.sampleimages.com (Phase 5)

**Why:** `windows\bin\release.ps1` builds a signed release for x64 and ARM64 on the Windows PC, which has no server access. It hands the release to the Mac session as a GitHub release, `windows-v<version>`, on the private repo. The Mac session puts it on the server, as `mac/bin/release.sh` does for the dmg.

**What a release holds** (all in the GitHub release; `<v>` is the version, for example `1.0.0`):

| File | Goes to | Cache |
|---|---|---|
| `Capture-<v>-x64-Setup.exe`, `Capture-<v>-arm64-Setup.exe` | `/download/windows/` | for good (names are versioned) |
| `com.meezer.capturesampleimages-<v>-win-<arch>-full.nupkg` (and `-delta.nupkg` from the second release on) | `/download/windows/` | for good |
| `releases.win-x64.json`, `releases.win-arm64.json`, `RELEASES-win-x64`, `RELEASES-win-arm64`, `assets.win-x64.json`, `assets.win-arm64.json` | `/download/windows/` | no-cache (the update feed) |
| `latest-windows.json` | `/download/` (beside the Mac's `latest.json`) | no-cache |

Installed copies check `https://capture.sampleimages.com/download/windows/` once a day (Velopack, channel `win-x64` or `win-arm64`), so the feed files must be served exactly as named. The files are uploaded as they are: nothing is signed or changed on the Mac.

**Change (Mac session):**
- **A publish script** (for example `web/bin/publish-windows.sh <version>`), built on the Mac's release rules:
  1. `gh release download windows-v<version>` into a temp folder.
  2. Check that `latest-windows.json`'s version is `<version>`, and above the live one unless the live file is missing.
  3. Upload the installers and `.nupkg` files first, and check each answers 200 with its size.
  4. Then upload the feed files, and only then `latest-windows.json`.
  5. Probe the live feed and `latest-windows.json`, and end with the SUMMARY block.
- **`web/public/.htaccess`:** add the cache rules in the table to `/download/windows/`. The feed files and `latest-windows.json` get no-cache, and the installers and packages are cached for good. `web/bin/deploy.sh` must keep leaving `download/` alone.
- **The download page** reads `latest-windows.json` as well as `latest.json`. It offers the installer for the visitor's OS: Windows on ARM gets the arm64 one, other Windows PCs x64, and both are listed. Its shape:

```json
{ "version": "1.0.0", "publishedAt": 1797400000,
  "x64":   { "url": "https://capture.sampleimages.com/download/windows/Capture-1.0.0-x64-Setup.exe",   "size": 82671700 },
  "arm64": { "url": "https://capture.sampleimages.com/download/windows/Capture-1.0.0-arm64-Setup.exe", "size": 75969927 } }
```

**Copy for the page** (matching the Mac's "Requires macOS 14.0 or later on Apple silicon. Open the disk image and drag Capture to Applications."):
- "Requires Windows 10 (version 2004) or later. Run the installer; Capture starts in the tray."
- Until the certificate builds reputation: "If Windows says it protected your PC, choose More info, then Run anyway. The installer is signed by MEEZER LLC."

**Status (2026-12-15): live.** `web/bin/publish-windows.sh 1.0.0 --first` published 1.0.0 (commit 54edf54 has the script, the cache rules and the download page): installers and packages in `https://capture.sampleimages.com/download/windows/`, the Velopack feed there (no-cache), and `https://capture.sampleimages.com/download/latest-windows.json`. The download page offers the visitor's installer (arm64 for Windows on ARM, otherwise x64, both listed). Next releases: hand off `windows-v<version>` as before; the Mac session runs `web/bin/publish-windows.sh <version>`.

## 4. The rebrand: Capture is now SampleImages, at sampleimages.com (release 1.0.1)

**Why:** the service moved to the root domain and took its name. Since 2026-12-15 the web app is `https://sampleimages.com`; `capture.sampleimages.com` 301s there, except `/i/` (pasted image links), `/download/` (installers and the update feeds) and `/api/`, which it keeps serving forever. The AI-image catalog that lived at sampleimages.com is at `catalog.sampleimages.com`. The Mac app shipped this as 1.0.4 (commit 1ebd0e7). Spec: `docs/specs/2026-12-15-rebrand-sampleimages-design.md`.

**Nothing breaks for an installed 1.0.0:** its feed `https://capture.sampleimages.com/download/windows/` still answers, its image links still load, and the API is unchanged (`https://api.sampleimages.com`). So this is a normal release, not a migration.

**Change** (a test first for each, as usual):

| What | Where | From → to |
|---|---|---|
| Product name people read: flyout title, tray tooltip, HUD and window titles, Settings ("You're on …", "Open … at login"), message boxes, the share target's `DisplayName` and `Description` | `UI/*.xaml`, `TrayIcon.cs`, `App.xaml.cs`, `packaging/share/AppxManifest.xml` | Capture → **SampleImages** |
| Start-menu shortcut and installer title | `release.ps1` `--packTitle` | `Capture` → `SampleImages` |
| Installer names | `release-lib.ps1` `Get-SetupName` | `Capture-<v>-<arch>-Setup.exe` → `SampleImages-<v>-<arch>-Setup.exe` |
| Update feed | `VelopackUpdates.FeedUrl`, `release.ps1` `$site` | `https://capture.sampleimages.com/download/windows/` → `https://sampleimages.com/download/windows/` (same folder; `latest-windows.json` URLs follow) |
| Web base ("Open web app") | `AppSettings.WebBase` | `https://capture.sampleimages.com` → `https://sampleimages.com` |
| User-Agent for fetched images | `RemoteImageFetcher.cs` | `Capture/1.0 (+https://capture.sampleimages.com)` → `SampleImages/1.0 (+https://sampleimages.com)` |
| HUD messages | wherever "…in Capture" is said | "Link ready in SampleImages", etc., as the Mac now says |

**Keep, on purpose** (identity and storage, not names people read):
- the Velopack package ID `com.meezer.capturesampleimages` and the channels `win-x64` / `win-arm64` — changing either makes 1.0.0 stop seeing updates;
- `--mainExe Capture.exe` and the assembly/project names `Capture.*` — Velopack's install folder and running-app checks follow them;
- the `%LocalAppData%\Capture` data folder, the Run-key value name `Capture` (`LoginItem.ValueName`), `app.manifest`'s `applicationId`, the share package's `Application Id`;
- Settings labels that name the action ("Capture", "Capture shortcut") — the Mac kept those too.

**Check on the PC before handing over:** after updating an installed 1.0.0 to 1.0.1, the Start-menu shortcut reads SampleImages (remove the old "Capture" one if Velopack leaves it), sign-in is kept, and "Open at login" still works. Note in the hand-off what Velopack did with the old shortcut.

**Hand-off:** as before, the GitHub release `windows-v1.0.1`; the Mac session runs `web/bin/publish-windows.sh 1.0.1`, which takes either installer prefix (`--dry-run` checks a release without uploading; `web/bin/test-publish-windows.sh` covers both prefixes).

**Status (2026-12-15): live.** GitHub release `windows-v1.0.1` (11 files, 30 signatures verified as MEEZER LLC; installers `SampleImages-1.0.1-x64-Setup.exe` and `SampleImages-1.0.1-arm64-Setup.exe`). Published with `web/bin/publish-windows.sh 1.0.1`. Commits cefab74 (the rebrand), d3c58f2 and bc36e8f (the update fix below).

- **Update from 1.0.0, checked on the PC.** Clean 1.0.0 from its real Setup, signed in as test@example.com, "Open Capture at login" on. Then Velopack applied 1.0.1 and restarted it in 2 s.
  - Start menu: Velopack **renamed** `Capture.lnk` to `SampleImages.lnk` (same target, `current\Capture.exe`). No old shortcut is left, so there's nothing to remove.
  - It also adds a `SampleImages.exe` launcher stub in the install folder beside the old `Capture.exe` stub. Both start the app.
  - Sign-in kept (`/api/me` answers for test@example.com).
  - "Open SampleImages at login" still on: the Run value (`Capture`) still points at `current\Capture.exe`, which is now 1.0.1.
  - The exe's product name and description say SampleImages.
- **Sharing still works.** Explorer → Share → SampleImages uploads and copies the link when the app is running, and starts the app when it isn't.
- **Fixed before handing over.** The first 1.0.1 build updated 1.0.0, then failed to restart with Windows error 0x80073CF9.
  - Cause: Velopack's update hook runs as `Capture.exe`, which carried the share package's identity. So re-registering the package was either deferred or blocked by the hook itself, and the relaunch raced it.
  - Fix: the identity moved to a small share-only exe, `Capture.Share.exe` (`windows/src/Capture.Share`). `Capture.exe` and its hooks now have none, so the registration completes at once.
  - This is a change to the "Keep, on purpose" list: `app.manifest`'s `applicationId` now lives in `Capture.Share`'s manifest. The package ID, the package's `Application Id` and everything else on the list are unchanged.


## 5. Share target hardening (release 1.0.2)

**Why:** a review of the 1.0.1 share fix (d3c58f2, bc36e8f), run from the Mac session on 2026-12-15, found no way for 1.0.1 → 1.0.2 to fail the way 1.0.0 → 1.0.1 did, but two quiet failures that should be fixed. 1.0.1 stays live meanwhile. Test first for each, as usual.

**Important:**
1. **Starting the app through Explorer is never checked** (`src/Capture.Share/Program.cs` `StartApp`). A child of a packaged process inherits its package identity, and the code relies on `explorer.exe <Capture.exe>` breaking out of the package. With "Launch folder windows in a separate process" on, a replacement shell, or Explorer restarting, Capture.exe could run inside the package. So could the Update.exe and hooks it starts, and the next update's registration would fail with 0x80073D02, which is only logged. Fix: start Capture.exe with `CreateProcess` and `PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY` = `PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_ENABLE_PROCESS_TREE` (the documented breakaway). Have Capture.exe and the hooks call `GetCurrentPackageFullName` at start and log a loud warning if they have an identity.
2. **A failed update-hook registration loses shares silently, with no retry** (`src/Capture.App/Platform/InstallHooks.cs` `RegisterAsync`). If it fails, 1.0.0's package (`Executable="Capture.exe"`) stays registered. Shares then launch Capture.exe, which no longer handles a ShareOperation, so the share is dropped and `ReportCompleted` is never called. Fix: at app start, compare the registered package's version (`PackageManager.FindPackagesForUser`) with the app's own, and re-register if it's older. That's safe now that Capture.exe has no identity.

**Minor:**
3. Capture.Share.exe has no top-level catch, and gives no feedback when both the hand-off and the start fail. Wrap `Main` in a try/catch that logs, and show a toast or MessageBox for that case.
4. A share can be ingested twice: `IngestWaitingShares` runs on a second launch while the pipe delivery is still uploading, so the first ingest's `ShareInbox.Remove` can show a false "drop failed". The pixel-hash dedupe prevents duplicate uploads. Fix: keep a set of in-flight share folders in AppModel.
5. `.partial` share folders are never cleaned up if Capture.Share.exe is killed mid-copy. Fix: at start, delete those older than about 10 minutes.
6. On uninstall while Capture.Share.exe is running, `RemoveAsync` throws (caught) and the share entry points at a deleted folder. Fix: retry once, or use force-shutdown removal options, on uninstall only.
7. `release.ps1` publishes both projects into one folder without checking: the app wins any file conflict. Fix: `Test-Path` Capture.Share.exe and Capture.Share.deps.json before makeappx, and optionally warn when a file is overwritten with different bytes.
8. The fallback start opens the flyout as a side effect of a share (the second instance sets OpenSignal). Pass a flag so a share doesn't open it.

**Tests to add:** extract Capture.Share's `Main` into a testable `Run(ISharedData?, send, start)` and cover each branch (no share, nothing collected, pipe ok, fallback start, start failed); the stale-registration re-register; a runtime no-identity check; and a test-release.ps1 check that the manifest's `Executable` exists in the publish folder.

**Hand-off:** as before, the GitHub release `windows-v1.0.2`; the Mac session runs `web/bin/publish-windows.sh 1.0.2`. Before handing over, update an installed 1.0.1 to 1.0.2 on the PC, and share from Explorer with the app running and with it closed.

**Status (2026-12-15): live.** `web/bin/publish-windows.sh 1.0.2` published GitHub release `windows-v1.0.2` (built from 87cf350): `https://sampleimages.com/download/latest-windows.json` says 1.0.2; `SampleImages-1.0.2-x64-Setup.exe` (82950760 bytes) and `SampleImages-1.0.2-arm64-Setup.exe` (76235288 bytes) answer 200 at full size; the Velopack feed lists 1.0.2 at sampleimages.com/download/windows/ and at capture.sampleimages.com/download/windows/ (for installed 1.0.0 copies), x64 and arm64.

- **All 8 points done, test first.** `check.ps1`: 563 passed, 0 failed (16 skipped as before); `test-release.ps1` 18/18.
  - 1: `Platform/BreakawayProcess.cs` starts Capture.exe with the desktop-app breakaway policy. `PackageIdentity` makes Capture.exe and the hooks log an error if they ever have an identity.
  - 2: at start, an installed copy re-registers the share package if it's missing or older than the app (`InstallHooks.RefreshAsync`).
  - 3: Capture.Share's `Main` is now `ShareFlow.RunAsync`, wrapped in a try/catch. If the share can't reach the app, a message says "Couldn't open SampleImages. What you shared will upload the next time you open it."
  - 4: AppModel keeps a set of in-flight shares.
  - 5: `.partial` folders older than 10 minutes are deleted at start.
  - 6: uninstall retries the removal once after 2 s.
  - 7: `release.ps1` stops before makeappx if Capture.Share's exe, dll, deps.json, runtimeconfig.json or the manifest's `Executable` is missing (`Get-MissingShareFiles`). The optional overwrite warning was skipped.
  - 8: a share starts the app with `--share`, which never opens the flyout.
- **Found by our own review and fixed:**
  - The breakaway isn't documented clearly enough to rely on, so Capture.Share starts the app paused and checks that it has no package before letting it run. If it does have one, Capture.Share ends it and starts it through Explorer instead.
  - Point 2 couldn't work if an old package had started the app inside it, so the app now restarts itself once outside the package first.
  - Startup no longer fails if the stale-folder cleanup or the re-register throws.
- **Update from 1.0.1, checked on the PC.**
  - Velopack applied 1.0.2 to the installed 1.0.1 and restarted it. The hooks went through, and the share package is now 1.0.2.0.
  - No identity error was logged, and the app stayed signed in as test@example.com.
- **Sharing from Explorer works.**
  - With the app running: the link was copied.
  - With the app closed: Capture.Share started it with no flyout, it uploaded and copied the link, and the started app has no package identity (`GetPackageFullName` = 15700).
  - Test captures deleted; the test device was revoked and the app signed out.

## 6. Themes (release 1.0.3)

**Why:** in dark mode and contrast themes, Settings and the tray window were hard or impossible to read. 1.0.3 follows the Windows theme (light, dark and contrast), live. No API or web change.

**Hand-off:** as before, the GitHub release `windows-v1.0.3` (11 files, 30 signatures verified as MEEZER LLC, built from 3024b74); the Mac session runs `web/bin/publish-windows.sh 1.0.3`.

**Status (2026-12-16): live.** `web/bin/publish-windows.sh 1.0.3` published GitHub release `windows-v1.0.3` (built from 3024b74): `https://sampleimages.com/download/latest-windows.json` says 1.0.3; `SampleImages-1.0.3-x64-Setup.exe` (82954752 bytes) and `SampleImages-1.0.3-arm64-Setup.exe` (76239248 bytes) answer 200; the Velopack feed lists 1.0.3 at sampleimages.com/download/windows/ and at capture.sampleimages.com/download/windows/ (for installed 1.0.0 copies), x64 and arm64.

## 7. Structural refactors (release 1.0.4)

**Why:** the plan `docs/plans/2026-12-21-structural-refactors-windows.md` (design `docs/specs/2026-12-21-structural-refactors-design.md`) restructured the Windows app before it goes public: `Capture.Shared` for the code both exes run, `CaptureEngine` over `DropBatcher`, `LinkCopier` and `RemoteSync`, `AppModel` built from `AppServices` over `AccountSession`, `RealtimeRunner` and `SnipCoordinator`, and `Capture.TestSupport` for the tests. No change in behaviour, UI, API calls or stored data; no API or web change. The packages gain one file, `Capture.Shared.dll`, signed like the others.

**Hand-off:** the GitHub release `windows-v1.0.4` (11 files, 34 signatures verified as MEEZER LLC, built from 2fda92e; the extra 4 are `Capture.Shared.dll`). **Mac session: please run `web/bin/publish-windows.sh 1.0.4`.**

**Checked on the PC (2026-12-21):** Pete installed 1.0.4 over 1.0.3 from the local installer and checked the running app by hand: it looks good. The automated suite (601 passed, 3 opt-in skips) and CI on x64 and arm64 pass.

**Status (2026-12-23): not published.** 1.0.5 (item 8) replaced it before it went out, so `windows-v1.0.4` was never put on sampleimages.com; installed copies go from 1.0.3 straight to 1.0.5, which carries these changes.

## 8. Share flyout icon (release 1.0.5)

**Why:** the Win11 right-click Share flyout showed SampleImages with a blank icon (the full Share window was fine). The flyout asks for the small logo at target sizes, which the share package didn't carry, and finds qualified logos only through `resources.pri`. 1.0.5 adds those logos and a `resources.pri` to the share package (and beside `Capture.Share.exe`); no app code, API or web change. 1.0.5 supersedes 1.0.4, so publishing 1.0.5 alone is enough.

PCs that installed 1.0.0 may also show the old name "Capture" there until Explorer restarts (a sign-out does it); that's Windows' cache, not the package.

**Hand-off:** the GitHub release `windows-v1.0.5` (11 files, 34 signatures verified as MEEZER LLC, built from 9cf610b). **Mac session: please run `web/bin/publish-windows.sh 1.0.5`** (instead of 1.0.4, if that isn't out yet).

**Checked on the PC (2026-12-23):** a signed test share package with the same logos and `resources.pri`, registered on this PC, put the icon in the flyout for Pete after an Explorer restart. The suite (617 passed, 3 opt-in skips) and CI on x64 and arm64 pass.

**Status (2026-12-23): live.** `web/bin/publish-windows.sh 1.0.5` published GitHub release `windows-v1.0.5` (built from 9cf610b), replacing 1.0.3: `https://sampleimages.com/download/latest-windows.json` says 1.0.5; `SampleImages-1.0.5-x64-Setup.exe` (83096520 bytes) and `SampleImages-1.0.5-arm64-Setup.exe` (76381056 bytes) answer 200; the Velopack feed lists 1.0.5 at sampleimages.com/download/windows/ and at capture.sampleimages.com/download/windows/ (for installed 1.0.0 copies), x64 and arm64.
