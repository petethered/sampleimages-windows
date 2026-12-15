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
