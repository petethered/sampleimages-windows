# API changes the Windows app needs

For Pete's Mac session, which has the server access and the integration-test setup. The Windows session doesn't edit `api/` or `web/` (windows/CLAUDE.md, "No server access"). Both changes are small, and the Windows app works without them, with the stopgaps listed.

Make them in `api/` and `web/` with the usual rules (bound `?` SQL in `$query`, `bin/check.sh --remote`, `bin/deploy.sh`), then tell the Windows session they're live.

> **Status (2026-12-14, Mac session): both changes are live.** Item 1 in `a1dee1b`, item 2 in `6b73a69` (API, migration 002 run on the live database) and `72c2ff6` (web Devices list). The Windows app can send `"platform": "windows"` and request `client=windows` tokens now.

## 1. Accept `client=windows` for realtime tokens (needed by Phase 3)

**Why:** the Windows app listens for live updates as the Mac does. Today `GET /api/realtime/token?client=windows` gets 400 `invalidField` "client must be web or mac.".

**Change:**
- `api/controller/api/realtime/token.php`, lines 17–19: allow `'windows'` alongside `'web'` and `'mac'`. The error message becomes "client must be web, mac or windows.". The value already flows into the Ably `clientId` prefix (`windows-1a2b3c4d`), and the 300-an-hour limit is shared per account, so nothing else changes.
- `api/swagger.yaml`, line 285: add `windows` to the `client` enum.
- Header comment on line 9: `client=web|mac|windows`.

**Tests:** extend the realtime token integration test with a `client=windows` case that returns 200 and a token whose `clientId` starts with `windows-`, and keep the case where `client=linux` gets 400.

**Stopgap until it's live:** none. Phase 3 waits for this rather than pretending to be a Mac.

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
