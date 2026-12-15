# BEHAVIOR.md: what the Mac app does, as a spec for Windows

This is the Mac app's behaviour written platform-neutrally. The Windows app matches it unless `SPEC.md` says otherwise. Each section names the Swift files that implement it and the tests that pin it: **port those tests as your checklist**. Swift paths are relative to `mac/Sources/`, test paths to `mac/Tests/CaptureCoreTests/`.

Quoted strings are the exact user-facing copy. Change only the platform words ("menu bar" → "tray", ⌃⇧4 → Ctrl+Shift+4, Finder → File Explorer, Keychain → Credential Manager).

When this file says "check <file>", the behaviour is subtle enough that you should read the Swift.

API details (endpoints, fields, errors) are in `API.md`.

---

## 1. Data model

### A capture record

One record per capture the app knows about (`CaptureCore/Store/CaptureRecord.swift`):

| Field | Type | Meaning |
|---|---|---|
| `id` | UUID | Local id; also names the files |
| `createdAt` | date | Capture time (for remote captures, the server's `createdAt`) |
| `kind` | `screenshot` \| `clipboard` | Sent to the API (§2) |
| `source` | `clipboard` \| `folder` \| `hotkey` \| `remote` \| `dropped` | Where it came from on this device. Local only, never sent. |
| `meta` | CaptureMeta | Exactly what's uploaded: `kind, createdAt, app?, window?, url?, ocr, tags, filename?` (API.md §5.1) |
| `pixelHash` | string | Dedupe key (§4) |
| `imageFile` | string | `"<id>.<ext>"` in `images/`; `ext` is `png` or `jpg` |
| `thumbFile` | string | `"<id>.jpg"` in `thumbs/` |
| `mime` | string | `image/png` or `image/jpeg` |
| `status` | see below | |
| `remote` | Capture subset? | `publicId, url, shareUrl, privateUrl, shared, createdAt, kind?, context?{app?, window?, url?, ocr, tags}` once uploaded |
| `remoteFetchedAt` | date? | When `remote` was last fetched (drives LinkPolicy, API.md §4) |
| `copyURLWhenUploadedBy` | date? | Hotkey only: copy when the upload finishes, if it's before this time |

### Status

| Status | Meaning | Shown as (`Components.swift` `StatusText`) |
|---|---|---|
| `queued` | waiting to upload | "Uploading" (or "Waiting for sign-in" while signed out) |
| `uploading` | in flight | "Uploading" |
| `uploaded` | done; `remote` set | "Uploaded" |
| `failed(message)` | won't upload without the user; a Retry link is shown | "Failed", plus the message |
| `held(message)` | waiting on the account (unverified email); rechecked every 5 min | "Waiting", plus the message |

A record is **pending** (never pruned) when it's queued, uploading or held.

### `records.json` shape

`windows/CLAUDE.md` asks for the Mac's JSON shape. The Mac uses Swift's default `JSONEncoder` (checked by encoding a sample):
- keys as the field names above;
- **null optionals are omitted**;
- UUIDs as uppercase strings;
- **dates as seconds since 2001-01-01 UTC** (Apple's reference date, so unix − 978,307,200), as a number;
- `status` as an object: `{"queued":{}}`, `{"uploading":{}}`, `{"uploaded":{}}`, `{"failed":{"_0":"Too large to upload (25 MB limit)."}}`, `{"held":{"_0":"Verify your email to upload"}}`;
- `meta.createdAt` and `remote.createdAt` are unix seconds (ints).

No file is ever moved between a Mac and a PC, so byte compatibility isn't needed. Keeping the key names and the status shape is easy. Using 2001-based dates is optional; if Windows uses unix seconds, say so in the plan.

Pinned by `LocalStoreTests.swift`.

---

## 2. Capture sources, kind and source

Ingest happens in `CaptureCore/CaptureEngine.swift` (`ingest`), and the sources are wired up in `Capture/AppModel.swift`.

| Source | Trigger | `source` | `kind` | `filename` | Notes |
|---|---|---|---|---|---|
| Clipboard image | the clipboard changed and the filter accepted it (§3) | `clipboard` | `screenshot` if the image carries the OS screenshot marker, else `clipboard` | none | the main source on Pete's Mac |
| Screenshot folder | a new screenshot file appears and its size settles | `folder` | `screenshot` | the file's name | read only, never changed |
| Hotkey (⌃⇧4) | the global shortcut | `hotkey` | `screenshot` | none | copies the chosen link when uploaded within 60 s (§8) |
| Drop | images dropped on the icon or the open menu | `dropped` | `screenshot` if marked, else `clipboard` | file name, or a URL's last path segment | links copied together (§14) |
| Remote | realtime `capture.created`, or catch-up | `remote` | from the server | none | stored as already `uploaded` (§13) |

**The screenshot marker (Mac):** macOS writes the EXIF UserComment `Screenshot` into every screenshot, including ⌘⇧4 to the clipboard (`ImageNormalizer.normalize`, `isScreenshot`). It's the only reliable sign. **Windows:** there's no such marker. Per windows/CLAUDE.md, use `screenshot` when the clipboard owner is the Snipping Tool process, or the file came from the Screenshots folder (verify the process names).

**Paused** (`paused` setting) stops the clipboard watcher and the folder watcher from ingesting. The hotkey still works (`CaptureEngineTests.pausedStillAllowsHotkey`).

On Windows the hotkey opens Snipping Tool (SPEC decision 4), and its result arrives through the clipboard. To keep the Mac's hotkey behaviour, the next clipboard image within a short window after the hotkey has to be ingested as `source: hotkey`. That's a Windows design decision for the plan.

Tests: `CaptureEngineTests` (`clipboardImageQueued`, `screenshotMarkedClipboardImageIsScreenshot`, `folderAndHotkeyAreScreenshots`, `notAnImageIgnored`), `DropIngestTests.screenshotExifMakesKindScreenshot`, `DropIngestTests.droppedRecordsKeepFilenameAndSourceDropped`.

### 2.1 Clipboard watcher

`CaptureCore/Inputs/PasteboardWatcher.swift`, tested by `PasteboardWatcherTests`.

- The Mac polls the change count every 0.3 s. Windows uses `WM_CLIPBOARDUPDATE` instead.
- Whatever is on the clipboard at launch isn't new and isn't captured (`ignoresWhatWasThereAtStart`).
- The app's own writes are skipped (§3.3).
- While paused, changes are seen but ignored. They aren't captured later.
- A copied **file** that is a single image is read from disk, if it's ≤ 200 MB, off the UI thread (`readsImageFileURL`).

### 2.2 Screenshot folder watcher

`CaptureCore/Inputs/FolderWatcher.swift` and `ScreenshotSettings.swift`, tested by `FolderWatcherTests` and `ScreenshotSettingsTests`.

- Only files created **after the watcher started** count (`ignoresFilesOlderThanSince`). Hidden files and non-regular files are skipped.
- A file is a screenshot if it has the OS screenshot attribute (`com.apple.metadata:kMDItemIsScreenCapture`), or its name matches `^(Screenshot|Screen Shot) .+\.(png|jpe?g|heic|tiff?)$` (case-insensitive). **Windows:** everything new in the Screenshots folder (`FOLDERID_Screenshots`, which OneDrive may redirect) with an image extension. Check that with Pete.
- **Size settling:** the size is checked every 0.5 s, and the file is emitted once the size has held for 2 checks in a row (`waitsForStableSize`). A file that vanishes is dropped.
- Each path is emitted once.
- **Never** move, rename, modify or delete a file there (`neverModifiesFile`).
- **Mode** setting `folderWatch` (§10):
  - `on` and `off` do what they say.
  - `auto` watches unless screenshots go to the clipboard, or every save-to-file shortcut is off.
  - The Mac re-evaluates every 60 s and on wake, and moves the watcher if the folder changed.
  - If the folder can't be opened, it retries on the next 60 s tick.
  - On Windows, decide what `auto` means (for example, watch whenever the folder exists).
- Settings shows the folder path (home abbreviated as `~`) and "watching" or "not watching".

### 2.3 Hotkey

`CaptureCore/Hotkey/GlobalHotkey.swift`, `KeyCombo.swift`, `Inputs/InteractiveCapture.swift`, `Capture/ShortcutRecorder.swift`, tested by `KeyComboTests` and `InteractiveCaptureTests`.

- The default is **Control-Shift-4** (⌃⇧4). A combo must include Control, Option/Alt or Command (Shift alone would steal typing). The display order is ⌃⌥⇧⌘ then the key, e.g. "⌃⇧4".
- On the Mac it runs the system crosshair (`screencapture -i <cache>/<uuid>.png`), saved into the app's cache, never the clipboard or the screenshot folder. An empty or missing file means the user cancelled. The cache file is deleted once ingested.
- If the capture fails and Screen Recording isn't allowed, the HUD says "Allow SampleImages in System Settings → Privacy & Security → Screen Recording" and opens that settings page. (Windows has no such permission.)
- If the shortcut can't be registered:
  - at launch, the menu notice is "⌃⇧4 is taken by another app. Choose another shortcut in Settings." with the button "Settings…";
  - in the recorder, the same text shows in red and the old shortcut is kept.
- The user can turn the shortcut off; it's stored as an empty value, which doesn't fall back to the default.
- While the recorder listens, the hotkey is unregistered.
- **Windows:** the shortcut opens Snipping Tool; the next image *Snipping Tool* copies within 60 s is the capture, with the app that was in front at the press as its context. Shortcuts Windows relies on (Alt+F4, Alt+Tab, Ctrl+Esc, Ctrl+C/V/X/Z/A) are refused in the recorder: "{shortcut} is used by Windows. Choose another shortcut."

### 2.4 Search (local)

`CaptureEngine.search`, tested by `CaptureEngineTests.searchMatchesAllTerms` and `emptySearchGivesNewest20`.

- The query is lowercased and split on whitespace.
- Every term must appear in `ocr + app + window + url + tags` (joined, lowercased).
- An empty query gives the **newest 20** (`recentCount`), although the store keeps 50.
- The search is local only; the API isn't searched.

---

## 3. The clipboard filter

`CaptureCore/Inputs/PasteboardFilter.swift`, tested by `PasteboardFilterTests` (a table of cases: port it as a table).

Decide in this order:

1. **Do-not-record markers.** If any is present, skip, and check this **before reading anything else**, file paths included. Mac markers:
   - `org.nspasteboard.ConcealedType`
   - `org.nspasteboard.TransientType`
   - `org.nspasteboard.AutoGeneratedType`
   - `com.meezer.capturesampleimages.self` (the app's own write)

   Windows equivalents (from windows/CLAUDE.md):
   - the format `ExcludeClipboardContentFromMonitorProcessing` (present = skip);
   - `CanIncludeInClipboardHistory` with value 0;
   - `CanUploadToCloudClipboard` with value 0;
   - your own self marker format.
2. **Excluded app.** If the foreground app is in the excluded list (§10), skip.
3. **Copied files.** If the clipboard holds file references, judge **only the files** (Finder/Explorer also put an icon image on the clipboard, which isn't what the user copied). Accept only when there's exactly **one** file, it's an image, and it isn't a PDF. Otherwise skip.
4. **Image data.** Accept the first present in preference order: PNG, JPEG, HEIC, TIFF. Windows order (CLAUDE.md): `PNG`, then `CF_DIBV5`, then `CF_DIB`.
5. Otherwise skip ("no image").

### 3.1 Default excluded apps (`AppSettings.defaultExcludedBundleIDs`)

```
com.1password.1password
com.agilebits.onepassword7
com.bitwarden.desktop
com.apple.keychainaccess
com.apple.Passwords
```

These are Mac bundle ids. Windows needs its own defaults, as process image names (1Password, Bitwarden, KeePass/KeePassXC, Windows Credential Manager UI…). Propose a list in the plan. Settings lets the user add and remove apps. With the list empty, the hint reads "No apps. Password managers are always skipped." (because they set the markers).

### 3.2 What happens after acceptance

The bytes go to `ingest` (§4). An image that can't be decoded is ignored silently.

### 3.3 Skipping the app's own writes

`CaptureCore/Clipboard/ClipboardWriter.swift`, tested by `PasteboardWatcherTests.ignoresSelfWrite` and `markedAsSelf`.

Every clipboard write the app makes:
1. clears the clipboard;
2. writes the content (text, or PNG for "copy image");
3. adds an empty item of the private type `com.meezer.capturesampleimages.self`;
4. tells the watcher the resulting change count, which the watcher then ignores.

Both guards are used: the marker type and the change-count ignore list. On Windows, register a private clipboard format and use `GetClipboardSequenceNumber`.

---

## 4. Dedupe and image normalising

`CaptureCore/Image/ImageNormalizer.swift`, tested by `ImageNormalizerTests`, `CaptureEngineTests.duplicatePixelsNotReingested` and `concurrentDuplicateIngestsMakeOneRecord`.

### 4.1 Normalising (before anything is stored)

Only the **first frame** is decoded. Undecodable bytes → ignored.

| Input | Output |
|---|---|
| PNG or JPEG, ≤ 25 MB (26,214,400 bytes) | **unchanged bytes** (`pngPassesThroughUnchanged`, `jpegPassesThroughUnchanged`) |
| any other format (TIFF, HEIC, GIF, BMP, WebP…) | re-encoded as **PNG**, if that's ≤ 25 MB (`tiffBecomesPNG`) |
| anything still over 25 MB | **JPEG at quality 0.9**. If still too big, scale by 0.75 and try again, up to 12 times. Throw if it never fits (`oversizeFitsUnderCap`). |

The output is `{data, mime, ext ("png" | "jpg"), width, height, pixelHash, isScreenshot}`. So the API only ever receives PNG or JPEG.

On Windows, a clipboard DIB becomes PNG (watch the bottom-up rows and the junk alpha channel, windows/CLAUDE.md).

### 4.2 The pixel hash

SHA-256, as lowercase hex, of the UTF-8 string `"{width}x{height}:"` followed by the decoded pixels as **RGBA8, sRGB, premultiplied alpha**, row-major. The same image as PNG and as TIFF gets the same hash (`samePixelsSameHashAcrossFormats`).

The hash only has to be stable on one machine: it's compared with records made by the same decoder. Windows can use WIC's `Pbgra32` (BGRA order) and needn't match the Mac's bytes. But it must make Snipping Tool's clipboard copy and its auto-saved file hash the same (windows/CLAUDE.md).

### 4.3 Dedupe rules in `ingest`

1. Normalise. If that fails, return nothing.
2. If a stored record has the same `pixelHash`, return **that** record. Nothing new is stored. For a hotkey capture, also copy its link (§8).
3. If the same hash is being ingested right now (an in-flight set), return nothing. Two quick copies of one image make one capture.
4. Otherwise build the record and store it.

### 4.4 Thumbnails

JPEG at quality 0.8, **240 px long edge**, orientation applied (`thumbnailLongEdgeIs240`). The latest card shows the full image; rows show the thumbnail.

---

## 5. Context gathered

`CaptureCore/Inputs/CaptureContext.swift`, tested by `CaptureContextTests`.

The foreground app is read **at the moment of capture**, before any async work: when the clipboard changed, the hotkey fired, a folder file arrived, or a drop happened.

| Field | Mac source | Sent as | Windows |
|---|---|---|---|
| app | foreground app's display name | `meta.app` | process product name or main window owner (SPEC §7) |
| window | title of that app's frontmost on-screen, layer-0 window with a non-empty name (needs Screen Recording; nil without it) | `meta.window` | `GetWindowText(GetForegroundWindow())` |
| url | browser page address: Safari and the Chrome family (`com.google.Chrome`, `com.brave.Browser`, `com.microsoft.edgemac`, `company.thebrowser.Browser`, `com.vivaldi.Vivaldi`) via AppleScript, with a **2 s timeout**; the child process is killed on timeout | `meta.url` | UI Automation, best effort, with a timeout and an off switch |
| display | **not gathered on the Mac** | — | Not gathered; the API has no field for it. |
| time | capture time | `meta.createdAt` | |

Rules:
- The URL is kept only if it parses as **http or https with a host**. Script noise such as "missing value" is dropped (`nonURLOutputDropped`).
- A timeout or error gives no URL, never a hang (`runnerTimeoutGivesNil`, `stuckRunnerStillTimesOut`).
- With no foreground app, every field is empty (`noFrontAppGivesEmpty`).
- For drops, a browser image's own address (`sourceURL`) **overrides** the page URL (`DropIngestTests.sourceURLBecomesTheContextURL`).
- Context for a remote capture comes from the server's `context`.

---

## 6. OCR and tags

`CaptureCore/Image/ImageAnalyzer.swift`, tested by `ImageAnalyzerTests`.

- **OCR (Mac):** Vision text recognition, accurate level, language correction on, automatic language. The top candidate of each line, joined with `\n`. A failure gives `""`.
- **Tags (Mac):** Vision classification, confidence ≥ 0.5, sorted by confidence, at most 10. Identifiers have `_` replaced by a space.
- Analysis runs on the normalised image before the record is stored, so `meta.ocr` and `meta.tags` are in the record and the upload.
- Both are sent in the upload's `meta` JSON: `ocr` as one string, `tags` as an array. They're cut to the API limits (100,000 chars; 50 tags × 100 chars).
- **Windows v1:** OCR through `Windows.Media.Ocr` (lines joined with `\n`, installed languages only, tile very tall images). `tags: []` (decision 3).

---

## 7. Upload queue and local store

`CaptureCore/Store/UploadQueue.swift` and `LocalStore.swift`, tested by `UploadQueueTests` and `LocalStoreTests`.

### 7.1 Queue

- **One at a time, oldest first** (`uploadsInOrder`). The queue's state *is* the records in the store, so it survives restarts. A record left `uploading` by a quit or crash goes back to `queued` on load (`queuedSurvivesRestart`).
- **When it drains:**
  - at start;
  - on every `kick()`: after each new capture, after sign-in, when `/me` shows a verified email, on wake;
  - every **5 minutes**, when held records also go back to `queued` (`heldGoesBackToQueuedOnWake`, `requeueHeldPutsHeldBack`).
- **Each upload:**
  1. mark it `uploading`;
  2. read the image file (if it's missing: `failed("The image file is missing.")`);
  3. call `POST /api/capture` with the multipart filename `imageFile`;
  4. on success (201 or 200 `existing`): `uploaded`, store `remote`, set `remoteFetchedAt = now`.
- **Errors:**

| Error | Result | The rest of the queue |
|---|---|---|
| 401 `unauthorized` | the record goes back to `queued`; the queue is flagged **signed out** | **stops** until a sign-in (`unauthorizedStopsAndKeepsQueued`) |
| 403 `emailNotVerified` | `held("Verify your email to upload")` | **stops** until the next 5-minute recheck or kick (`emailNotVerifiedHolds`) |
| permanent (`tooLarge`, `unsupportedType`, `invalidField`, other 4xx) | `failed(message)`, no retry (`tooLargeFailsWithoutRetry`) | continues |
| network error | retry with backoff; **doesn't count** toward the cap (`networkErrorsDontCountTowardTheCap`) | waits |
| 5xx, 429 | retry with backoff; after **8** such errors on one record: `failed("The server kept failing on this one.")` (`persistentServerErrorFailsAndQueueMovesOn`) | then continues |

- **Failure messages:**
  - `tooLarge` → "Too large to upload (25 MB limit)."
  - `unsupportedType` → "This kind of image can't be uploaded."
  - `invalidField` or another 4xx → the server's `errorMessage`
  - fallback → "Upload failed."
- **Backoff:** `min(2^attempt, 300)` seconds, attempt counting from 1 (2, 4, 8 … 300), or `Retry-After` clamped to 1–300 (`backoffCapsAtFiveMinutesAndHonoursRetryAfter`). **A `kick()` during a backoff wait ends it at once and resets the attempt count** (`kickCutsBackoffShort`): a new capture after the network returns shouldn't wait 5 minutes.
- **Retry** (the user's "Retry" link) puts a `failed` or `held` record back to `queued` and kicks (`retryRequeuesFailed`).
- Every status change is reported to the engine (`reportsEachChange`), which drives the hotkey copy, the drop batches and the echo cleanup.
- **Offline:** captures just stay queued. Nothing is lost. The menu-bar icon shows "uploading".

### 7.2 After a 401

The app calls `GET /api/me`:
- 401 again → delete the token, signed-out state, HUD "Signed out. Sign in again to upload.";
- success → resume the queue;
- offline → leave it.

(`Capture/AppModel.swift` `signOutIfTokenRevoked`.)

### 7.3 Local store

- **Root:** Mac `~/Library/Application Support/Capture/`; Windows `%LOCALAPPDATA%\Capture\`.
- **Layout:** `records.json` (all records, newest first), `images/<id>.<png|jpg>`, `thumbs/<id>.jpg`.
- **Keeps the newest 50.** Pruning runs on every add: records past the 50th are deleted with their two files, **unless they're pending** (queued, uploading, held), which are always kept (`prunesToFiftyKeepsUnuploaded`).
- Records are sorted by `createdAt`, newest first (`newestFirst`). Every change is saved atomically (write a temp file, then rename).
- Removing a record deletes its two files from the store, never anything outside it.
- Settings → General shows the folder, a "Show in Finder" button (→ "Show in File Explorer") and the hint "The newest 50 are kept on this Mac; everything is on the web."

---

## 8. Copy actions

`CaptureEngine.swift` (`copyImage`, `copyURL`, `copyShareURL`, `copyAIPaste`), `Clipboard/AIPasteFormatter.swift`, `Clipboard/LinkPolicy.swift`. Tested by `CaptureEngineTests` (the copy* and hotkey* tests) and `AIPasteFormatterTests`.

Each copy shows a HUD message (§9) and briefly turns its button into a check mark (1.2 s).

| Action | Needs `uploaded`? | What it does | HUD |
|---|---|---|---|
| **Copy image** (click the picture) | no | Puts the stored image on the clipboard **as PNG** (re-encodes a JPEG). The picture shows a "Copied" badge. | "✓ Image copied" |
| **Copy URL** (link icon) | yes | The fresh `remote.url` (shared → public, else private), refreshed per LinkPolicy first | "✓ Link copied" |
| **Copy share URL** (share icon) | yes | **Always** `PATCH {shared:true}` first, stores the result, copies `shareUrl` | "✓ Share URL copied"; on error "Couldn't share it: check your connection" (or the 401/404 messages) |
| **Copy for AI paste** (accent button) | yes | The AI paste block below, with the fresh `remote.url` | "✓ Copied for AI paste" |

- **Before the upload finishes,** the link buttons are disabled. If one is triggered anyway, the HUD says "Still uploading…" (`copyBeforeUploadDoesNothing`).
- **Refresh rules** (API.md §4): refetch if the links were fetched over 24 h ago. If the refetch fails transiently, use the stored link only when shared, or private with ≥ 7 days left. Otherwise:
  - 401 → "Sign in again to copy links."
  - 404 → "This capture was deleted on the web."
  - other → "Couldn't refresh the link: check your connection"
- Tests: `copyURLUsesFreshLinkWithoutFetching`, `copyURLRefreshesStaleLink`, `copyURLOfflineNearExpiryRefuses`, `copyURLOfflineStillValidCopies`, `copyURLDeletedOnWebRefuses`, `copyURLSignedOutRefuses`, `shareFailureSaysSo`.

### 8.1 The AI paste format (`AIPasteFormatter.format`)

```
{Word} ({source}):
{link}
Page: {meta.url}                       ← only if url is non-blank
Text in image: "{ocr}"                 ← only if ocr is non-blank after collapsing
Tags: {tag1}, {tag2}, …                ← only if there are tags; at most 8
```

- `{Word}` is `Screenshot` when `kind == screenshot`, else `Image`.
- `{source}` is the parts below joined with `", "`:
  - app and window both non-blank → `{app} — "{window}"` (an em dash with a space each side, the window in straight double quotes);
  - app only → `{app}`;
  - window only → `"{window}"`;
  - then always the capture time as `yyyy-MM-dd HH:mm` in the **local time zone**, invariant culture.
- `ocr`: every run of whitespace, newlines included, collapses to one space. If the result is longer than **500** characters, it's cut to 500 and `…` (U+2026) is appended, giving 501.
- Lines are joined with `\n` (LF), with no trailing newline.
- The app, window and URL come from the record's `meta`; for a remote capture, from the server's context.

Example (from `AIPasteFormatterTests.fullBlock`, UTC):

```
Screenshot (Terminal — "ssh user@host", 2026-12-14 09:57):
https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=…
Text in image: "Error 502 Bad Gateway …"
Tags: terminal, error message
```

A browser capture:

```
Screenshot (Safari — "Docs", 2026-12-14 09:57):
https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=…
Page: https://example.com/a
```

With no app or window: `Screenshot (2026-12-14 09:57):\n{link}`.

### 8.2 Hotkey auto-copy

`CaptureEngine.recordDidChange`, `startHotkeyFeedback`, `hotkeyDeadlinePassed`, `copyExistingForHotkey`.

- A hotkey capture sets `copyURLWhenUploadedBy = now + 60 s`.
- The setting `controlShift4Copies` picks what's copied: `defaultLink` (Copy URL), `shareLink` (Copy share URL) or `aiPaste` (`hotkeyCopiesChosenKind`).
- If signed out at capture time, the HUD says "Sign in to upload: the link will be in SampleImages" at once (`hotkeyWhileSignedOutSaysSo`).

When the record changes:

| Change | Result |
|---|---|
| `uploaded` before the deadline | clear the deadline, run the chosen copy (`hotkeyCopiesURLWhenUploadedInTime`) |
| `uploaded` after the deadline | clear it, HUD "Link ready in SampleImages"; the clipboard is untouched (`hotkeyLateUploadDoesNotTouchClipboard`) |
| `failed` | clear it, HUD "⚠ Upload failed: retry"; the clipboard is untouched (`hotkeyFailureLeavesClipboard`) |
| `held` | HUD "Verify your email to upload: the link will be in SampleImages" (`hotkeyHeldForVerificationSaysSo`) |

- **When the 60 s are up** and the record is still queued or uploading, the HUD says "Still uploading: the link will be in SampleImages" (`hotkeyStillUploadingAtDeadlineSaysSo`). If it's already uploaded, nothing is said (`hotkeyDeadlineQuietOnceUploaded`).
- **Hotkey on an image already captured:** if it's uploaded, copy now; otherwise set a new 60 s deadline and kick (`duplicateHotkeyCopiesExistingLink`).
- **Clipboard and folder captures never auto-copy** (`clipboardUploadDoesNotCopy`).

---

## 9. HUD

`Capture/HUD.swift` (the window) and `CaptureEngine.HUDMessage` (the strings).

- A small borderless, **non-activating** panel (it never takes focus or the mouse): a capsule with a material background, 14 pt semibold text, 16/10 padding.
- It appears centred horizontally at the **top of the screen that has the mouse**, 12 px below the menu bar.
- It stays 1.5 s, then fades out over 0.3 s.
- A new message replaces the old one and restarts the timer. The same text twice still shows again (a message id bumps each time).
- On every Space and over full-screen apps. On Windows: a topmost, no-activate (`WS_EX_NOACTIVATE`, `WS_EX_TRANSPARENT`) window, not a Windows toast (SPEC §6).

Exact strings:

| Constant | String |
|---|---|
| linkCopied | `✓ Link copied` |
| shareCopied | `✓ Share URL copied` |
| aiCopied | `✓ Copied for AI paste` |
| imageCopied | `✓ Image copied` |
| linksCopied(n>1) | `✓ {n} links copied` (n = 1 uses `✓ Link copied`) |
| linkReady | `Link ready in SampleImages` |
| linksReady | `Links ready in SampleImages` |
| uploadFailed | `⚠ Upload failed: retry` |
| stillUploading | `Still uploading…` |
| stillUploadingLink | `Still uploading: the link will be in SampleImages` |
| refreshFailed | `Couldn't refresh the link: check your connection` |
| shareFailed | `Couldn't share it: check your connection` |
| deletedOnWeb | `This capture was deleted on the web.` |
| signInToCopy | `Sign in again to copy links.` |
| signInForLink | `Sign in to upload: the link will be in SampleImages` |
| verifyForLink | `Verify your email to upload: the link will be in SampleImages` |
| dropUploading | `Uploading… the link will be copied when it's done` |
| dropUploadingSeveral | `Uploading… the links will be copied when they're done` |
| onlyImages | `Only images can be uploaded` |
| downloadFailed | `Couldn't download that image` |
| (AppModel) | `Signed out. Sign in again to upload.` |
| (AppModel, Mac only) | `Allow SampleImages in System Settings → Privacy & Security → Screen Recording` |

`…` is U+2026; `✓` is U+2713; `⚠` is U+26A0. Apostrophes are straight (`'`).

---

## 10. Settings

`CaptureCore/Settings/AppSettings.swift`, tested by `AppSettingsTests` and `KeyComboTests.settingsHotkeyDefaultsAndPersists`. The Mac stores them in UserDefaults; Windows uses `%LOCALAPPDATA%\Capture\settings.json` with the same keys.

| Key | Type | Default | Meaning |
|---|---|---|---|
| `apiBase` | URL string | `https://api.sampleimages.com` | Dev override, no UI, read at launch (API.md §1) |
| `paused` | bool | `false` | Stop clipboard and folder capture |
| `controlShift4Copies` | `defaultLink` \| `shareLink` \| `aiPaste` | `defaultLink` | What the hotkey copies |
| `folderWatch` | `auto` \| `on` \| `off` | `auto` | Screenshot-folder watching |
| `excludedBundleIDs` | string[] | the list in §3.1 | Never capture while these apps are in front |
| `hotkey` | `{keyCode, modifiers}` JSON, or an **empty value = off** | ⌃⇧4 | Global shortcut. Missing key = default; empty = turned off. |
| `settingsTab` | `account` \| `capture` \| `shortcut` \| `general` | `account` | The last settings tab (UI state) |

Not stored in settings:
- launch at login (read back from the OS);
- the device token (secret store);
- `webBase` (fixed `https://sampleimages.com`).

### 10.1 Settings window (direction S3, "Refined tabs")

`Capture/SettingsView.swift`. Window title "SampleImages Settings", then the tab title. Tabs (icon over label): **Account, Capture, Shortcut, General**. Windows keeps the same four tabs. Labels are right-aligned in a 132 px column; the pane is 500 wide, with a fixed minimum height of 340 so switching tabs doesn't resize the window; switching isn't animated.

**Account, signed in:**
- Header: an accent circle with the email's first letter uppercased, the email (or "Signed in (offline)" if it's unknown), and a status dot plus text:
  - "Verified" (green) or "Not verified yet: check your inbox" (amber);
  - with " · live updates on" appended while realtime runs.
- Row "This Mac": the device name.
- Row "Live updates":
  - on: "On: captures from your other devices appear in the menu as they're made."
  - off: "Off: they'll appear when SampleImages next connects."
- Button "Sign out", with the hint "Removes this Mac's sign-in from the Keychain. To remove it from your account too, sign it out on the web under Settings → Devices."

**Account, signed out:**
- Header: a grey person icon, "Not signed in", "Sign in to upload your captures and get their links."
- Rows:
  - "Email" (placeholder `you@example.com`);
  - "Password";
  - "This Mac" (prefilled with the computer name; hint "How this Mac appears in your devices on the web.").
- The error text, in red, above the button.
- Button "Sign in", which reads "Signing in…" while busy. It's disabled while busy or while either field is empty, and it's the default (Enter) button. The password is cleared on success.

**Capture:**
- Row "Capture": the toggle "Screenshots and copied images" (on = not paused).
- Row "Screenshot folder": a segmented Auto / On / Off control, with the hint "{path} · watching" or "{path} · not watching".
- Row "Never capture from": the list of excluded apps, each with its icon, name, and a remove (x) button with the tooltip "Remove {name}". An app that isn't installed shows its id plus "not installed". Below the list, the button "Add app…".

**Shortcut:**
- Row "Capture shortcut": the recorder. The taken message shows in red. Hint: "Shows the same crosshair as ⌘⇧4, then copies once the upload finishes."
- Row "It copies": a segmented Link / Share link / AI paste control. Hint by value:
  - Link: "Private unless the capture is shared."
  - Share link: "Shares the capture, then copies its public link."
  - AI paste: "The link plus the text in the image, ready to paste to Claude."

**General:**
- Row "Startup": the toggle "Open SampleImages at login".
- Row "Updates": the toggle "Check for updates automatically", the button "Check now…", and the hint "You're on SampleImages {version}." Sparkle checks daily; "Check now…" opens Sparkle's window. (Windows: Velopack checks daily, and "Check now…" answers in the HUD: "SampleImages is up to date.", "SampleImages {version} is available. Click the tray icon to install it." or "Couldn't check for updates. Try again later.")
- Row "Your captures": the path, "Show in Finder", and the hint "The newest 50 are kept on this Mac; everything is on the web."

---

## 11. Launch at login

`Capture/AppModel.swift` `launchAtLogin`. Not stored in settings: it's read from the OS each time the General pane appears (`SMAppService.mainApp.status == .enabled`) and set by registering or unregistering. Errors are logged, not shown. Off by default.

Windows: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, read back including `StartupApproved` (windows/CLAUDE.md).

---

## 12. Sign in and sign out

`Capture/AppModel.swift` (`signIn`, `signOut`, `loadAccount`, `signOutIfTokenRevoked`, `refreshAccountIfStale`, `signInMessage`).

**Sign in:**
1. Trim spaces from the email.
2. `POST /api/device` with the device name.
3. Save the token to the secret store. If that fails: "Couldn't save the sign-in to the Keychain."
4. The account is now `{email as typed, emailVerified}`.
5. Resume the queue (clears its signed-out stop, then kicks).
6. `GET /api/me`, which replaces the email; kick the queue if verified.
7. Start realtime.

Sign-in error text (shown in Settings):

| Error | Text |
|---|---|
| `invalidLogin` | "That email and password don't match an account." |
| `rateLimited` | "Too many sign-in attempts. Wait 15 minutes and try again." |
| network | "Can't reach api.sampleimages.com. Check your connection." |
| anything else | "Sign-in failed. Try again in a minute." |

**Launch with a token:**
- `GET /api/me`, then start realtime.
- If `/me` is 401: sign out.
- If offline: keep the account as `{email: "", verified: true}` ("Signed in (offline)") and let uploads retry. The account is refreshed later, after an upload or on wake, while its email is empty or unverified.

**Sign out** (the button, or a confirmed 401): delete the local token, clear the account, cancel realtime. **No API call.** The device stays listed on the web until it's revoked there. Local records and queued captures are kept: queued ones wait for the next sign-in. While signed out, the clipboard and folder still capture and queue.

---

## 13. Realtime application

`CaptureEngine.swift` (`apply`, `catchUp`, `addRemote`, `refreshRemote`, `removeRemote`, `dropRemoteCopies`), `Realtime/DownloadGate.swift`. Tested by `RemoteSyncTests`. The connection itself is in API.md §6.

Realtime runs while signed in. Settings shows "live updates on" while it runs (Windows: from its first connection until it stops). It stops on a 401.

### 13.1 `capture.created` (`addRemote`)

1. If this publicId is already being fetched, return.
2. If any record has this publicId, return (`createdForKnownPublicIdDoesNothing`).
3. **Wait 3 s** (`echoSettle`), then check again. This is the own-upload echo: this device's upload response may not have arrived yet (`ownUploadEchoBeforeResponseMakesOneRecord`).
4. `GET /api/capture/{id}`. On any error (404, offline), give up quietly; the next catch-up retries (`notFoundWhileFetchingIsIgnored`).
5. Download `privateUrl`, **at most 2 downloads at once**, the rest in order (`atMostTwoDownloadsAtOnce`).
6. Normalise it and make a thumbnail.
7. Skip it if:
   - its pixel hash is in flight or already stored (this device's own capture, still uploading);
   - a record now has the publicId;
   - the publicId was deleted meanwhile (`deleteDuringDownloadDoesNotBringItBack`).
8. Store it with:
   - `source: remote`, `status: uploaded`;
   - `remote` = the capture, `remoteFetchedAt = now`;
   - `createdAt` and `kind` from the server (`kind` defaults to `screenshot` if missing);
   - `meta` built from the server context (`app`, `window`, `url`, `ocr`, `tags`, no filename).

   So AI paste and search work on it (`remoteContextFeedsAIPasteAndSearch`). It shows as "{app} · other device" (`remoteRecordsSayWhereTheyCameFrom`), and its image and thumbnail are stored like any other (`createdFromAnotherMacAddsRecordWithImageAndThumb`).

### 13.2 `capture.updated`

If any local records have the publicId, `GET` it and save the result over each (links, `shared`) (`updatedRefreshesLinksAndShared`). Otherwise do nothing.

### 13.3 `capture.deleted`

At once:
1. remember the id (the last 200);
2. remove every record with that publicId, and its files (`deletedRemovesRecordAndFiles`).

Unknown ids are ignored (`deletedUnknownIsIgnored`). Never touch the screenshot folder.

`settings.updated` is ignored.

### 13.4 Catch-up (on every realtime connect and reconnect)

1. `GET /api/captures?limit=20`. On failure, do nothing.
2. **Window:**
   - if the list has fewer than 20 entries, it covers everything;
   - otherwise it covers captures from the oldest listed `createdAt` onward.
3. For each local record **with a publicId** (records not yet uploaded are left alone, `catchUpLeavesUnuploadedCapturesAlone`):
   - if it's listed, and `shared` or `privateUrl` differ, save the fresh copy;
   - if it's not listed and inside the window, it was deleted elsewhere, so **remove it** (`catchUpRemovesCapturesDeletedElsewhereAndRefreshesTheRest`, `catchUpWithAShortListRemovesAnythingMissing`).
4. For each listed capture with no local record: add it (as in §13.1, without the 3 s settle and the GET, since the data is in hand), **only if** it's newer than the oldest local record, or the store is empty (`catchUpAddsOnlyMissingNewerCaptures`, `catchUpOnAnEmptyStoreTakesTheNewest`).

### 13.5 Own-upload cleanup

When this device's upload reaches `uploaded`, remove any **other** record with `source: remote` and the same publicId (`uploadSuccessRemovesDuplicateRemoteRecord`).

---

## 14. Drag and drop

`CaptureCore/Inputs/DropReader.swift`, `DropLoader.swift`, `RemoteImageFetcher.swift`, `CaptureEngine.ingestDropped`, `Capture/StatusItemDropTarget.swift`, `Capture/AppModel.ingestDrop`. Tested by `DropReaderTests`, `DropLoaderTests`, `DropIngestTests` and `RemoteImageFetcherTests`.

**Windows scope:** drops on the open flyout only (tray icons aren't drop targets). It's Phase 6 in SPEC.

### 14.1 Drop targets (Mac)

- The menu-bar icon and the open menu.
- A small "Drop here to upload" panel appears just below the icon during a drag, because Dock-stack drags never land on the icon itself.
- Hovering checks the offered **types only**, never the data (reading the data makes a browser render its image on every mouse move).
- The drop accepts copy, generic or link operations, never move.

### 14.2 Reading a drop (`DropReader.items`)

For each dragged item, in order, the **first** rule that applies:

1. **A file** → if it's an image file (not a folder), read its bytes, `filename` = its name. Never modify it (`neverModifiesTheSourceFile`). A non-image file → skipped.
2. **Image data** (PNG, TIFF, JPEG, HEIC) → those bytes, with `sourceURL` = the item's http(s) address if it has one.
3. **A file promise** (Chrome on the Mac) → it must be taken up during the drop. Its files go into a fresh temp folder; wait up to **30 s**; judge each file by its **bytes**, not its name (`promisedImageWithoutAnExtensionIsKept`); delete the folder afterwards. A timeout counts as a failed download. **Windows** has no promises: a browser drags an image as a *virtual file* (`FileGroupDescriptorW` + `FileContents`, read at index 0 during the drop), judged by its bytes the same way (`VirtualImageWithoutAnExtensionIsKept`).
4. **An address:**
   - `data:image/…;base64,…` → decoded;
   - `http`/`https` → downloaded by `RemoteImageFetcher`, with `filename` = the last path segment (none if empty or `/`) and `sourceURL` = the address.
5. Anything else (PDFs, folders, text, other schemes) → **skipped** (`skipsPDFsFoldersTextAndOtherSchemes`).

Order is kept across all kinds (`mixedDropKeepsOrder`). A downloaded or promised file that isn't an image → skipped. A download error → counted as `failedDownloads`.

### 14.3 After loading (`ingestDropped`)

1. Each image goes through `ingest` with `source: dropped`, its `filename`, and its `sourceURL` as `meta.url`. Duplicate ids (same pixels) count once. An image already captured counts as uploaded at once (`alreadyCapturedImageCountsAsUploaded`).
2. **No images:**
   - any failed download → "Couldn't download that image";
   - otherwise → "Only images can be uploaded".
3. **Signed out** → "Sign in to upload: the link will be in SampleImages"; never copies (`droppedWhileSignedOutSaysSignInAndNeverCopies`).
4. Otherwise create a **batch** with a **60 s deadline** and settle it at once. If it's still waiting:
   - 1 image → "Uploading… the link will be copied when it's done";
   - more → "Uploading… the links will be copied when they're done".
5. **Settling** runs on every record change of a batch member:
   - any member `held` → drop the batch, "Verify your email to upload: the link will be in SampleImages" (`heldForVerificationSaysVerifyAndNeverCopies`);
   - `failed` members are dropped from the batch; if none remain → "⚠ Upload failed: retry" (`allFailingCopiesNothing`);
   - when **all remaining members are uploaded**:
     - past the deadline → "Links ready in SampleImages" (`uploadAfterSixtySecondsCopiesNothingAndSaysLinksReady`);
     - otherwise get each one's fresh link (LinkPolicy) and copy them **one per line (`\n`), in drop order, in one clipboard write**, with HUD "✓ Link copied" or "✓ {n} links copied" (`severalDroppedImagesCopyAllLinksInDropOrderOnce`, `oneFailureStillCopiesTheOthers`);
     - if no fresh link could be had → "Couldn't refresh the link: check your connection".
6. **When 60 s pass** with the batch still waiting: drop it, "Links ready in SampleImages" (`dropDeadlinePassingWhileUploadingSaysLinksReady`).

### 14.4 RemoteImageFetcher rules

`CaptureCore/Inputs/RemoteImageFetcher.swift`. These mirror the API's `api/src/RemoteImage.php`. **Keep the two in step; they share test vectors** (`api/tests/Unit/RemoteImageTest.php`).

- **Address checks** (failure = *refused*):
  - the address is ≤ 4000 characters;
  - the scheme is `http` or `https`;
  - there's no username or password;
  - the port is absent or the default (80 for http, 443 for https);
  - the host is non-empty.
- **Resolve:** an IP literal (brackets stripped) is used as is. Otherwise resolve every A/AAAA record; no results = *unreachable*. **Every** resolved IP must be public, otherwise *refused* (`refusesHostsResolvingToPrivateAddresses`).
- **Redirects:** at most **3**, each checked the same way. A fourth, or one that fails a check, means *refused*.
- **Fetch:**
  - **10 s** in all;
  - an ephemeral session with **no cookies** and no cache;
  - `User-Agent: SampleImages/1.0 (+https://sampleimages.com)`;
  - `Accept: image/*`.
- **Response:**
  - non-2xx → *status*;
  - a `Content-Length` over 25 MB, or more than **26,214,400 bytes** while streaming → *tooLarge*;
  - bytes that aren't an image by magic number → *notImage* (counted as *skipped*, not a failed download).
- The Mac can't pin the connection to the checked IP (the server does). That's accepted on the user's own machine. On .NET you *can* pin, with `SocketsHttpHandler.ConnectCallback`. It's worth doing.

**Image magic bytes** (`looksLikeImage`):

| Format | Bytes |
|---|---|
| PNG | `89 50 4E 47` |
| JPEG | `FF D8 FF` |
| GIF | `GIF8` |
| TIFF | `49 49 2A 00` or `4D 4D 00 2A` |
| BMP | `BM` |
| WebP | `RIFF` + 4 bytes + `WEBP` |
| ISO-BMFF | bytes 4–7 `ftyp`, then brand `heic`, `heix`, `mif1`, `msf1`, `heif`, `hevc`, `avif` or `avis` |

**Non-public IPv4 ranges** (blocked; `isPublicV4`):

```
0.0.0.0/8        10.0.0.0/8       100.64.0.0/10    127.0.0.0/8
169.254.0.0/16   172.16.0.0/12    192.0.0.0/24     192.0.2.0/24
192.88.99.0/24   192.168.0.0/16   198.18.0.0/15    198.51.100.0/24
203.0.113.0/24   224.0.0.0/4      240.0.0.0/4
```

(240.0.0.0/4 includes 255.255.255.255.)

**Non-public IPv6** (`isPublicIP`):
- `::ffff:a.b.c.d` (IPv4-mapped): judged by the IPv4 rules;
- the first 64 bits all zero (`::/64`: `::`, `::1`, IPv4-compatible, SIIT `::ffff:0:…`);
- `fc00::/7` unique-local;
- `fe80::/10` link-local and `fec0::/10` site-local (the check is the first byte `FE` with the top bit of the second byte set);
- `ff00::/8` multicast;
- `2002::/16` 6to4;
- `2001:0000::/32` Teredo;
- `2001:db8::/32` documentation;
- `2001:10::/28` ORCHID;
- `64:ff9b::/32` NAT64 (covers both `/96` and `64:ff9b:1::/48`);
- `100::/64` discard;
- anything that isn't a valid IP → not public.

**Test vectors** (all must be **non-public**):

```
127.0.0.1  10.1.2.3  172.16.0.1  192.168.1.1  169.254.169.254  100.64.0.1  0.0.0.0
224.0.0.1  ::1  ::  fc00::1  fe80::1  ::ffff:127.0.0.1  ::ffff:10.0.0.1  not-an-ip
192.0.0.1  192.0.2.1  198.18.0.1  198.51.100.1  203.0.113.1  192.88.99.1  239.1.1.1
255.255.255.255  ff02::1  fec0::1  2001:db8::1  100::1  2001:10::1
64:ff9b::a9fe:a9fe  64:ff9b::7f00:1  64:ff9b:1::1  ::ffff:0:7f00:1  2002:7f00:1::  2001::1
```

Public: `93.184.216.34`, `2606:2800:220:1::`.

Refused addresses (`refusesSchemesPortsCredentialsAndLongURLs`): `ftp://x.example/a.png`, `file:///etc/passwd`, `https://u:p@x.example/a.png`, `https://x.example:8443/a.png`, and any address over 4000 characters.

---

## 15. The menu (direction C, "Latest first")

`Capture/MenuView.swift`, `LatestCard.swift`, `CaptureRow.swift`, `Components.swift`; tokens in `Capture/DesignTokens.swift` (accent `#D9542B`, the only accent; menu width 380; hero image height 196; row height 48; row thumbnail 52×36; the list scrolls past 300 px). No unit tests: check against the Swift and the design canvas linked in `mac/CLAUDE.md`. DESIGN.md has the Windows version.

From top to bottom:

1. **Header:** "SampleImages" (13 pt semibold), and on the right a search field 180 wide with a magnifier and the placeholder "Search text in captures".
2. **One notice** (accent wash background, accent `!` icon), the first that applies:
   - signed out → "Sign in to upload: captures are queued." with the button "Sign in…" (opens Settings);
   - any record held → "{held message}. The link in your inbox finishes it.", i.e. "Verify your email to upload. The link in your inbox finishes it." (no button);
   - an update was found → "SampleImages {version} is available." with the button "Install…" (Windows: the HUD says "Downloading the update. SampleImages restarts when it's ready.", then the app quits and restarts into it);
   - the shortcut couldn't be registered → "⌃⇧4 is taken by another app. Choose another shortcut in Settings." with the button "Settings…".
3. **Empty state** (when there are no results), centred, secondary colour:
   - with no search: "Nothing captured yet. Take a screenshot or copy an image.";
   - while searching: "No captures match."
4. **Latest card** (only when not searching): the newest record.
   - **The image**, filling 196 px tall with rounded corners. A click copies the image, with the tooltip "Copy the image".
   - **A source line:**
     - the app in semibold (or "Screenshot" / "Clipboard" by kind when there's no app; plus " · other device" for remote);
     - then, in secondary text, `“{window}” · ` (curly quotes) and the relative time ("2 min. ago" style, named presentation, e.g. "yesterday");
     - on the right, the status label.
   - **For a failed or held record:** the reason in red (up to 3 lines), and a "Retry" link for failed only.
   - **A button row:**
     - **"Copy for AI paste"**: the one accent button, full width, 32 tall, with a sparkles icon. Its label becomes "Copied" with a check for 1.2 s. Tooltip "Copy the link with the text in the image, ready to paste to Claude".
     - Then two 36×32 icon buttons: link (tooltip "Copy URL") and share (tooltip "Copy share URL").
     - All three are disabled (the accent at 40 %) until the capture is uploaded.
5. **"Earlier"** section label (11 pt semibold, secondary, a hairline above). Hidden while searching, when every result shows as a row.
6. **Rows**, each 48 tall:
   - a 52×36 thumbnail (a click copies the image);
   - the app in semibold plus ` “{window}”` in secondary, on one line;
   - below it: the relative time · the status (or the reason in red plus "Retry" for failed);
   - on the right, three 26×26 icon buttons: sparkles "Copy for AI paste", link "Copy URL", share "Copy share URL". They're at 35 % opacity and disabled until uploaded.
   - The row gets a hover wash.
7. **Footer** (a hairline above): "Open web app" (opens `https://sampleimages.com`), "Pause capture" / "Resume capture", "Settings…", then on the far right "Quit". These are quiet text buttons that darken on hover.

Without a search, the list shows the newest 20 (the latest card plus 19 rows). While searching, it shows every match among the stored records.

**Menu-bar icon state** (`AppModel.menuBarSymbol`), first match wins:

| State | Icon |
|---|---|
| paused | pause |
| signed out, or any record failed or held | warning triangle |
| any record queued or uploading | upload arrow |
| otherwise | camera viewfinder |

---

## 16. Privacy rules

From `mac/CLAUDE.md` and the code. They're not optional.

- **Never log** the device token, OCR text, window titles, URLs (page addresses, dropped addresses, image links) or clipboard contents. The Mac logs through `os.Logger` (subsystem `com.meezer.capturesampleimages`), with user-derived values marked private.
- What it does log:
  - counts, byte sizes and type identifiers ("clipboard image (public.png, 12345 bytes)");
  - error class names;
  - retry attempt numbers;
  - "drag entered / drop" (category `drop`).
- Never log a dropped address. The server logs only `capture-from-url: refused <reason>`.
- Windows: the `Log` wrapper redacts by default, and `check.ps1` fails on logging calls that pass these values (windows/CLAUDE.md).
- **Do-not-record markers and excluded apps** (§3) are privacy rules. Something a password manager marked must never be uploaded (SPEC anti-goal).
- **Screenshot folder:** read only. Never move, rename, modify or delete. Dropped source files are read only too.
- **Remote deletes** remove only the app's own store files, never anything in the screenshot folder.
- **Temp files:** hotkey captures (in the cache) and promised drop files (in the temp folder) are deleted once read.
- **The token** lives only in the OS secret store, and only in the `Authorization` header. It's never sent to image links (`/i/` downloads carry no auth) or to dropped addresses.

---

## 17. Test checklist (Swift test files → behaviour)

| Test file | Section |
|---|---|
| `PasteboardFilterTests` | §3 |
| `PasteboardWatcherTests` | §2.1, §3.3 |
| `FolderWatcherTests`, `ScreenshotSettingsTests` | §2.2 |
| `InteractiveCaptureTests`, `KeyComboTests` | §2.3 |
| `ImageNormalizerTests` | §4 |
| `ImageAnalyzerTests` | §6 |
| `CaptureContextTests` | §5 |
| `CaptureEngineTests` | §2, §4.3, §8, §2.4 |
| `AIPasteFormatterTests` | §8.1 |
| `LinkPolicyTests` | §8, API.md §4 |
| `UploadQueueTests` | §7.1 |
| `LocalStoreTests` | §1, §7.3 |
| `AppSettingsTests` | §10 |
| `TokenStoreTests` | §12 (secret store round trip) |
| `APIClientTests`, `MultipartTests` | API.md §2, §5 |
| `SSEParserTests`, `RealtimeClientTests` | API.md §6 |
| `RemoteSyncTests` | §13 |
| `DropReaderTests`, `DropLoaderTests`, `DropIngestTests`, `RemoteImageFetcherTests` | §14 |

Shared test helpers are in `Fakes.swift` (a fake API, clipboard, script runner and clock) and `Fixtures.swift` (generated block images with distinct pixels).
