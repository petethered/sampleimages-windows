# Capture for Windows: v1 spec

The product spec is `docs/specs/2026-12-14-capture-design.md`; this file says how it applies on Windows. Behaviour not listed here matches the Mac app (`BEHAVIOR.md`). The open decisions in `windows/CLAUDE.md` can change the scope below.

## Why

Pete works with Claude over SSH, where screenshots can't be pasted. Capture turns every screenshot or copied image into a link Claude can fetch. On Windows, the same must happen with no extra steps: snip, and the link (or the AI paste text) is one click away in the tray.

## Goals for v1

1. **Tray icon and flyout.**
   - Left-click opens a borderless flyout above the tray, laid out like the Mac menu: the latest capture large, earlier ones as rows, search, footer. See `DESIGN.md`.
   - Right-click gives a small context menu: Open, Settings…, Quit.
2. **Sign in** with email and password. The app gets a device token (API.md) and stores it in Credential Manager. It also shows a sign-out and a "Not verified" state.
3. **Automatic capture:**
   - clipboard images, through the clipboard listener, honouring the do-not-record markers and the excluded apps;
   - new files in the Screenshots folder (setting: Auto / On / Off, as on the Mac);
   - dedupe by pixel hash, including the Snipping Tool double arrival.
4. **Upload queue:**
   - persisted;
   - retries with backoff;
   - works offline and catches up;
   - the newest 50 kept locally.
5. **Copying:** a click on a thumbnail copies the **image**. Buttons copy the **link**, the **share link** and **AI paste** (the exact formats are in BEHAVIOR.md). What Ctrl+Shift+4 copies (link, share link or AI paste) is a Shortcut setting, as on the Mac.
6. **HUD:** a small topmost, no-focus toast near the cursor or the tray ("✓ Link copied" and the rest of the Mac's strings). Not Windows toasts.
7. **Context:**
   - the foreground app (process and product name);
   - window title;
   - time;
   - browser address, best effort through UI Automation, with a setting to turn it off. Chrome and Edge show addresses without the scheme, so one read without it is taken as https (http for localhost and IP addresses): an http-only page can be recorded as https.
8. **OCR** through `Windows.Media.Ocr`, sent as the capture's text. Tags are out (decision 3).
9. **Hotkey:**
   - Ctrl+Shift+4 by default, with a recorder in Settings;
   - opens Snipping Tool (decision 4); the result arrives through the clipboard and its link is copied once uploaded, as on the Mac;
   - shows a clear message if the hotkey is taken.
10. **Realtime:**
    - listens on the account's channel over SSE;
    - captures made elsewhere appear as "· other device";
    - deletes remove the local record;
    - reconnects after sleep.
    Needs `client=windows` on the API first (CLAUDE.md, "No server access").
11. **Settings window**, with the Mac's S3 tabs: Account, Capture, Shortcut, General. Launch at login lives here.
12. **Drops onto the open flyout** (Phase 6) upload like Mac drops: files, browser images, addresses fetched under the same rules. The links are copied one per line.
13. **Release** (its own phase): Velopack per-user installer with updates, Authenticode signing through Azure Artifact Signing (set up; `SIGNING.md`), x64 + ARM64. Download from capture.sampleimages.com, through a separate `latest-windows.json` next to the Mac's `latest.json`. The web download page then detects the OS (a web change made from the Mac session). Built in Phase 5 (`docs/plans/2026-12-15-capture-windows-phase5.md`); the hosting and download page are `API-CHANGES.md` item 3.
14. **Share target** (Phase 5, added by Pete 2026-12-15): Capture appears in the Windows Share window (Snipping Tool, Photos, Explorer) through a signed package with external location. A shared image uploads like a drop and its link is copied.

## Out of v1

- Image tags (decision 3).
- Our own capture overlay (decision 4).
- Send To → Capture, and dropping on the tray icon (impossible).
- Clipboard text history (Plan 5 on the Mac comes first).
- A full MSIX and winget (after releases are stable). The small share package is the only MSIX in v1.

## Anti-goals

These would make it a failure even if it works.

- It changes or deletes anything in the user's Screenshots folder.
- It uploads something a password manager marked as do-not-record.
- It logs a token, OCR text, a window title or an address.
- It steals focus: the HUD and flyout must never take the keyboard from the app the user is in, except when the user opens the flyout.
- It's heavy: the app should idle under 1% CPU and about 100 MB of private memory (what Task Manager's Memory column shows; the working set also counts the .NET and WPF code shared with other apps). Measured in Phase 1: 0.00% CPU, 51 MB private.

## Phases

From the feasibility report:

| Phase | Scope | Effort |
|---|---|---|
| 0. Prep | Decisions, solution skeleton, `Log` wrapper, `check.ps1` green, CI from `ci/windows.yml` | ~0.5 day |
| 1. MVP | Tray + flyout, sign in, clipboard and Screenshots-folder upload, dedupe, queue, copy actions, HUD, launch at login, app + window title | ~5–6 days |
| 2. Context and OCR | OCR, browser addresses, excluded apps | ~2–3 days |
| 3. Realtime | SSE, catch-up, other-device captures (after the API change) | ~1.5 days |
| 4. Hotkey | `RegisterHotKey` + recorder, Snipping Tool | ~1–2 days |
| 5. Release | Velopack, signing in CI, x64 + ARM64, download | ~2 days |
| 6. Later | Drops onto the flyout, Send To, clipboard text | ~2 days |

Write one plan per phase, or one for 0–1 and one per later phase. Pete reviews each plan before it's built.
