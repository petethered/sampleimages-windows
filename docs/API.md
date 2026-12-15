# API.md: the Capture API as a desktop client uses it

This is the API surface the Mac app uses, written so the Windows app can be built from it without reading Swift. Everything here was checked against three sources: `api/swagger.yaml`, the PHP controllers in `api/controller/api/`, and the Mac client in `mac/Sources/CaptureCore/API/`. Where they disagree, a **Disagreement** note says which one the server actually does. The PHP is the truth.

Source files:
- Client: `mac/Sources/CaptureCore/API/APIClient.swift`, `APIModels.swift`, `Multipart.swift`
- Realtime: `mac/Sources/CaptureCore/Realtime/RealtimeClient.swift`, `RealtimeEvent.swift`, `SSEParser.swift`
- Link freshness: `mac/Sources/CaptureCore/Clipboard/LinkPolicy.swift`
- Tests that pin it: `mac/Tests/CaptureCoreTests/APIClientTests.swift`, `MultipartTests.swift`, `LinkPolicyTests.swift`, `RealtimeClientTests.swift`, `SSEParserTests.swift`, `RemoteSyncTests.swift`

---

## 1. Hosts

| What | URL | Notes |
|---|---|---|
| API | `https://api.sampleimages.com` | Every `/api/...` call. The default base. |
| Image links | `https://capture.sampleimages.com/i/...` | Returned in capture responses. Never build them yourself; use the URLs the API gives you. |
| Web app | `https://capture.sampleimages.com` | Opened by the footer's "Open web app". Not overridable. |

**The `apiBase` override.** On the Mac, the UserDefaults key `apiBase` (a full URL such as `http://localhost:8080`) replaces the API base. It's for development only, has no UI, and is read once at launch (`AppSettings.swift`, tested by `AppSettingsTests.apiBaseOverride`). For Windows, use the same key name in `settings.json`, with the same meaning. The web base (`webBase`) is always `https://capture.sampleimages.com`.

The desktop client calls `api.sampleimages.com` directly. It doesn't need CORS. (The web app calls `capture.sampleimages.com/api/` same-origin for CORS reasons that don't apply to a desktop client.)

---

## 2. Requests and the envelope

### Request rules

- **JSON bodies** must be sent with `Content-Type: application/json`. Any other content type is read as an empty body, so the fields come out "missing".
- The Mac sends `Accept: application/json` on every API call.
- **Timeouts** (Mac): 15 s for ordinary calls, 60 s for uploads and image downloads.
- **Path IDs** are percent-encoded so that only alphanumerics pass through unchanged (`pathSafe`). A real publicId is 16 characters of `[0-9A-Za-z]`.
- **CSRF:** the `X-Requested-With: capture` header is needed only for cookie-authenticated requests. Bearer requests don't need it, and the Mac doesn't send it.

### Success envelope

```json
{ "meta": { "code": 200, "timestamp": 1797273334 }, "data": <payload>, "pagination": { ... } }
```

Only `data` matters to the client. `pagination` appears only on `GET /api/captures`.

If a 2xx body can't be decoded, the Mac treats that as a permanent failure, `rejected(status, "The server's answer couldn't be read.")`, and doesn't retry it (`APIClientTests.unreadable2xxIsPermanent`).

### Error envelope

```json
{
  "meta": { "code": 413, "timestamp": 1797273334, "errorType": "tooLarge", "errorMessage": "That file is over the 25 MB limit." },
  "data": null,
  "error": "That file is over the 25 MB limit."
}
```

- `errorType` is stable and meant for code.
- `errorMessage` (repeated in `error`) is plain-language copy for people.
- A non-JSON error body is possible, for example a 502 HTML page from the proxy. Fall back to the status code.

### Mapping errors (`APIClient.error(status:data:response:)`)

Map by `errorType` first, then by status. The order matters: a 401 from sign-in is `invalidLogin`, not `unauthorized`, and a 413 can be `invalidField`.

| `errorType` | Client error | Permanent? |
|---|---|---|
| `invalidLogin` | `InvalidLogin` | — |
| `unauthorized` | `Unauthorized` | no (it's account-wide, handled specially) |
| `emailNotVerified` | `EmailNotVerified` | no (it's held, see below) |
| `tooLarge` | `TooLarge` | **yes** |
| `unsupportedType` | `UnsupportedType` | **yes** |
| `invalidField` | `InvalidField(errorMessage)` | **yes** |
| `rateLimited` | `RateLimited(retryAfter)` | no |
| anything else | by status, below | |

| Status (no known `errorType`) | Client error |
|---|---|
| 401 | `Unauthorized` |
| 413 | `TooLarge` |
| 415 | `UnsupportedType` |
| 429 | `RateLimited(retryAfter)` |
| other 4xx | `Rejected(status, errorMessage or the HTTP reason phrase)`, **permanent** |
| 5xx | `Server(status)`, transient |
| transport failure | `Network(reason)`, transient |

`retryAfter` comes from the `Retry-After` header, read as whole seconds.

> **Disagreement:** the JSON API never sends `Retry-After`. Only the `/i/` image route does. So `retryAfter` is always null for API calls, and the upload queue falls back to its own backoff. Keep the header parsing anyway; it costs nothing.

Pinned by `APIClientTests` (the parameterised error test and `permanence`).

### errorType values a desktop client can meet

| errorType | Status | Where | Server message (`errorMessage`) | What the Mac shows |
|---|---|---|---|---|
| `missingFields` | 400 | sign-in | "Enter your email and password." | "Sign-in failed. Try again in a minute." (the button is disabled while either field is empty, so this shouldn't happen) |
| `invalidLogin` | 401 | sign-in | "That email and password don't match an account." | "That email and password don't match an account." |
| `rateLimited` | 429 | sign-in | "Too many sign-in attempts. Wait 15 minutes and try again." | "Too many sign-in attempts. Wait 15 minutes and try again." |
| (network) | — | sign-in | — | "Can't reach api.sampleimages.com. Check your connection." |
| (anything else) | — | sign-in | — | "Sign-in failed. Try again in a minute." |
| `unauthorized` | 401 | any authed call | "Sign in first, then try again." | Upload: the queue stops and items stay queued ("Waiting for sign-in"). After a `GET /api/me` confirms the 401, the token is deleted and the HUD says "Signed out. Sign in again to upload." Copy: HUD "Sign in again to copy links." |
| `emailNotVerified` | 403 | upload | "Confirm your email address first. Check your inbox for the link." | The record is held with "Verify your email to upload". The menu notice reads "Verify your email to upload. The link in your inbox finishes it." |
| `tooLarge` | 413 | upload | "That file is over the 25 MB limit." or "That image has too many pixels to process. Use one under 20,000 pixels on a side." | Failed: "Too large to upload (25 MB limit)." |
| `invalidField` | 413 | upload | "meta is too large. Keep the OCR text under 100,000 characters." | Failed, with the server's message |
| `missingFile` | 400 | upload | `Attach the image as the "file" field.` | Failed, with the server's message |
| `unsupportedType` | 415 | upload | "Only PNG, JPEG, HEIC, TIFF, WebP, GIF and AVIF images can be uploaded." | Failed: "This kind of image can't be uploaded." |
| `notFound` | 404 | get / patch / delete a capture | "No such capture. It may have been deleted." | Copy: HUD "This capture was deleted on the web." Realtime fetch: ignored silently. |
| `invalidField` | 400 | realtime token, PATCH | e.g. "client must be web or mac." | Realtime: backs off and retries (see §6) |
| `rateLimited` | 429 | realtime token | "Too many live-update connections. Try again in an hour." | Realtime: backs off |
| `realtimeUnavailable` | 503 | realtime token | "Live updates are unavailable right now. …" | Realtime: backs off |
| `serverError` | 500 | anywhere | "Something went wrong on our side. Try again in a minute." | Transient: retried |
| `csrfHeaderMissing` | 403 | cookie requests only | — | Never seen with Bearer |

The other Mac copy fallbacks are "Couldn't refresh the link: check your connection" (copying a link) and "Couldn't share it: check your connection" (copying a share link).

---

## 3. Auth

### Sign in: `POST /api/device`

The desktop sign-in. It runs the same checks, limits and errors as the web `/api/login` (`Auth::signInOrFail`), then issues a device token.

Request (JSON, no auth):

```json
{ "email": "test@example.com", "password": "…", "name": "Pete's PC" }
```

| Field | Rule |
|---|---|
| `email` | at most 255 bytes |
| `password` | at most 1000 bytes |
| `name` | The device's display name, shown on the web under Settings → Devices. The Mac cuts it to the longest prefix of whole characters that fits in **100 UTF-8 bytes** (`APIClient.prefix`, `APIClientTests.longDeviceNameCutTo100Bytes`). The Mac's default is the computer name. |

> **Disagreement / gotcha:** swagger says `name` has `maxLength: 100`, as if a longer one were rejected. The server (`controller/api/device/POST.php`) actually treats a name over 100 bytes, or a blank one, as missing and stores **"Mac"**. A Windows client must cut the name to 100 bytes itself, or the device shows up as "Mac". The planned `platform` field (windows/CLAUDE.md, decision 7) would fix the wording on the server.

Response **201**:

```json
{ "meta": {...}, "data": { "token": "<43-char base64url>", "user": { "email": "…", "emailVerified": true, "shareByDefault": false } } }
```

- `token` is base64url of 32 random bytes. The server accepts Bearer tokens matching `^[A-Za-z0-9_-]{20,100}$`. It's shown once; only its SHA-256 is stored.
- The Mac uses `user.emailVerified`. It takes the email from what the user typed (trimmed of spaces) until `GET /api/me` replaces it.

Errors: 400 `missingFields`, 401 `invalidLogin`, 429 `rateLimited`. **Failed** sign-ins are limited to 10 per IP and 10 per email in 15 minutes; successful ones don't count.

### Using the token

Every authenticated call sends:

```
Authorization: Bearer <token>
```

Store the token in the OS secret store. The Mac uses the Keychain, service `com.meezer.capturesampleimages`, account `deviceToken`. Windows: Credential Manager with the same target and user (windows/CLAUDE.md). Never log it.

### `GET /api/me`

Response 200: `data: { email, emailVerified, shareByDefault }`. The Mac calls it:
- at launch when a token exists;
- after sign-in;
- after a completed upload while the account looks stale (email unknown because the launch was offline, or not yet verified);
- on wake;
- to confirm a 401 before deleting the token.

401 here means the token is dead, so the Mac signs out locally.

### Sign out and revoking a device

- **What the Mac does:** it deletes the token from the Keychain and stops realtime. **It makes no API call.** The token stays valid on the server until it's revoked on the web (Settings → Devices). The Settings hint says exactly this: "Removes this Mac's sign-in from the Keychain. To remove it from your account too, sign it out on the web under Settings → Devices."
- **Available but unused by the Mac:**
  - `GET /api/device` → `data: [{ id, name, created, lastUsed }]`, most recently used first.
  - `DELETE /api/device/{id}` → 200 `{ok: true}`, or 404 `notFound` "No such device." A client doesn't know its own device id from sign-in, so revoking itself would mean matching by name. Not recommended; copy the Mac.

### What a 401 means

The token was revoked (signed out on the web), a password reset signed out every device, or the account was deleted. Handle it account-wide:
1. stop the upload queue and leave the records queued;
2. confirm with `GET /api/me`;
3. if that's 401 too, delete the token, show the signed-out state and the HUD "Signed out. Sign in again to upload.";
4. stop realtime.

The confirmation step exists because a 401 can come from a request that left before a fresh sign-in (`AppModel.signOutIfTokenRevoked`).

---

## 4. Capture objects

### `Capture` (every capture response, `Model/Capture::toApi`)

| Field | Type | Meaning |
|---|---|---|
| `publicId` | string | 16 chars `[0-9A-Za-z]` |
| `kind` | `"screenshot"` \| `"clipboard"` | |
| `createdAt` | int | unix seconds (the client's capture time) |
| `uploadedAt` | int | unix seconds |
| `width`, `height`, `sizeBytes` | int | |
| `mime` | string | e.g. `image/png` |
| `shared` | bool | |
| `url` | string | **The default link:** `shareUrl` when shared, otherwise `privateUrl`. This is what "Copy URL" copies. |
| `shareUrl` | string | `https://capture.sampleimages.com/i/{publicId}.{ext}`. Works only while shared. |
| `privateUrl` | string | `shareUrl` + `?t={token}`. Valid until the UTC midnight after 30 days, or until revoked. The same string all day. |
| `thumbUrl` | string | `…/i/{publicId}.thumb.webp?t=…`, WebP with a 400 px long edge |
| `originalUrl` | string | Signed link to the original bytes (differs from `privateUrl` for HEIC/TIFF, whose link serves a PNG copy) |
| `context` | object | `{ app, window, url, ocr, tags[], userTags[], notes, filename }`. `app`/`window`/`url`/`filename` can be null; `ocr` and `notes` default to `""`, the lists to `[]`. |

The Mac decodes `publicId, url, shareUrl, privateUrl, shared, createdAt, kind, context{app, window, url, ocr, tags}` and ignores the rest (`RemoteCapture`, `RemoteContext` in `APIModels.swift`).

### The private-link token and `LinkPolicy`

`t` is base64url (no padding) of 24 bytes: an **8-byte big-endian unix expiry**, then a 16-byte HMAC (`api/src/LinkToken.php`). A client can read the expiry without the key:

```
token = query param "t" of privateUrl
bytes = base64url-decode(token)        // add '=' padding, map - → +, _ → /
if len(bytes) != 24: unknown
expiry = big-endian uint64 of bytes[0..8]   // unix seconds
```

Rules (`LinkPolicy.swift`, `LinkPolicyTests.swift`):

| Rule | Value |
|---|---|
| `refreshAfter` | A stored capture's links are refetched (`GET /api/capture/{id}`) before copying if they were fetched **more than 24 h ago**, or never (`remoteFetchedAt` missing). |
| `minimumLife` | When that refresh fails for a *transient* reason (network, 5xx, 429), the stored link may still be copied if it's **shared**, or if it's private with **at least 7 days** left before its expiry. Otherwise the copy is refused and the error shown. |
| Not transient | 401 → "Sign in again to copy links." 404 → "This capture was deleted on the web." Other → "Couldn't refresh the link: check your connection". |

`remoteFetchedAt` is set whenever a capture object is stored from any API response (upload, get, patch, catch-up).

---

## 5. Endpoints the Mac calls

| # | Method and path | Used for |
|---|---|---|
| 1 | `POST /api/device` | sign in (§3) |
| 2 | `GET /api/me` | account state (§3) |
| 3 | `POST /api/capture` | upload |
| 4 | `GET /api/capture/{publicId}` | refresh a link; fetch a capture made elsewhere |
| 5 | `PATCH /api/capture/{publicId}` `{shared: true}` | "Copy share URL" |
| 6 | `GET /api/captures?limit=20` | catch-up after a realtime (re)connect |
| 7 | `GET /api/realtime/token?client=mac` | realtime token |
| 8 | `GET <privateUrl>` (no auth) | download a capture made elsewhere |

The Mac does **not** call `DELETE /api/capture`, `/api/settings`, `/api/device` (GET/DELETE), `/revoke` or `/api/capture/from-url`. They're documented in §5.9 for completeness.

### 5.1 Upload: `POST /api/capture`

`multipart/form-data`, Bearer auth, 60 s timeout. Two parts, in this order (`APIClient.upload`, `MultipartTests`):

| Part | Content |
|---|---|
| `meta` | A text field holding JSON-encoded `CaptureMeta` (below) |
| `file` | The image. `filename="<record id>.<ext>"` (e.g. `3F2A….png`), `Content-Type: image/png` or `image/jpeg` |

Multipart layout, exactly as the Mac writes it:

```
--capture-<UUID>\r\n
Content-Disposition: form-data; name="meta"\r\n
\r\n
{"kind":"screenshot",...}\r\n
--capture-<UUID>\r\n
Content-Disposition: form-data; name="file"; filename="<id>.png"\r\n
Content-Type: image/png\r\n
\r\n
<bytes>\r\n
--capture-<UUID>--\r\n
```

In header values, `"` is written as `%22`, CR as `%0D` and LF as `%0A` (`MultipartTests.quotesInFilenameAreEscaped`). .NET's `MultipartFormDataContent` is fine, as long as the parts are named `meta` and `file` and the file part has a filename and a content type.

**`CaptureMeta`** (JSON keys exactly as below):

| Key | Type | Client limit (cut before sending) | Notes |
|---|---|---|---|
| `kind` | `"screenshot"` \| `"clipboard"` | | No other values. Server: anything else → `screenshot`. |
| `createdAt` | int, unix seconds | | Capture time on the client. Server: before 2000-01-01, or more than 1 day in the future → upload time. |
| `app` | string or omitted | 200 chars | Foreground app's display name |
| `window` | string or omitted | 1000 chars | Window title |
| `url` | string or omitted | 4000 chars | Browser page address, or the source address of a dropped web image |
| `ocr` | string, always present | 100,000 chars | `""` when nothing was read |
| `tags` | string[], always present | 50 tags, each 100 chars | `[]` on Windows v1 (no tags, decision 3) |
| `filename` | string or omitted | 500 chars | Original file name: screenshot-folder file, dropped file, or a dropped URL's last path segment. Omitted for clipboard and hotkey. |

The Mac omits null optionals (Swift's encoder leaves them out); sending `null` works the same. It cuts each field to the limits above (`CaptureMeta.truncated()`, `APIClientTests.metaTruncation`). Swift's `prefix` counts characters (grapheme clusters); the server counts code points (`mb_substr`). Cutting by .NET `string` length (UTF-16 units) is a little stricter, so it's safe.

> **Disagreement:** the Swift comment on `CaptureMeta.Limit` says a field over its limit gets 400 `invalidField`. The server doesn't do that for upload meta: `Capture::normalizeContext` silently cuts `app`/`window`/`url`/`ocr`/`filename` to their limits, **drops** (not cuts) tags longer than 100 chars, keeps the first 50 tags, and drops empty strings. The only meta error is a `meta` field over **1 MB raw**, which gives **413** `invalidField` (swagger lists only `tooLarge` for 413). Cut on the client anyway, so OCR is never lost to the 1 MB cap.

Responses:

| Status | Meaning |
|---|---|
| **201** | Stored. `data` = `Capture` + `"existing": false`. The server publishes `capture.created`. |
| **200** | These exact **bytes** were already uploaded by this account. `data` = the existing `Capture` + `"existing": true`. No realtime event. |
| 400 `missingFile` | no `file` part |
| 401 `unauthorized` | |
| 403 `emailNotVerified` | held, see BEHAVIOR.md |
| 413 `tooLarge` | over 25 MB (26,214,400 bytes), or a body over 26 MB, or the image is over 20,000 px on a side or 50 megapixels |
| 413 `invalidField` | `meta` over 1 MB |
| 415 `unsupportedType` | not a PNG/JPEG/HEIC/TIFF/WebP/GIF/AVIF the server can read |

> **Gotcha:** the server's byte dedupe is exact-bytes only. The client's pixel-hash dedupe (BEHAVIOR.md) is what stops the same picture arriving as PNG and as BMP from becoming two captures.

`shared` starts from the account's `shareByDefault` at upload time.

### 5.2 Get one: `GET /api/capture/{publicId}`

200 → `data: Capture`. 404 `notFound` → "No such capture. It may have been deleted." Used to refresh links (§4) and to fetch a capture another device made (§6).

### 5.3 Share: `PATCH /api/capture/{publicId}`

JSON body. The Mac sends only `{"shared": true}`, every time "Copy share URL" is pressed: it always asks the server, because the capture may have been unshared or deleted on the web. 200 → `data: Capture`. The client stores the result and copies `data.shareUrl`.

Other fields the server accepts: `userTags` (≤ 50 × 100 chars), `notes` (≤ 10,000 chars). A field that's present but invalid → 400 `invalidField`. Any change publishes `capture.updated`. Unsharing purges the public link from Cloudflare.

### 5.4 List and catch-up: `GET /api/captures`

The Mac calls `GET /api/captures?limit=20`, with no other parameters, after each realtime (re)connect. 200 → `data: Capture[]`, newest first, plus:

```json
"pagination": { "nextCursor": "12345" | null, "hasMore": true, "limit": 20 }
```

Parameters (all optional): `q`, `from`, `to` (unix seconds), `kind` (`screenshot|clipboard`), `shared` (`0|1`), `app`, `tag`, `cursor`, `limit` (default 50, **clamped** to 1–100, not rejected). With `q`/`app`/`tag`, a page can come back short or empty with `hasMore: true`; keep paging. The catch-up logic is in §6.4.

### 5.5 Download an image: `GET <privateUrl>`

A plain GET of the signed link, **without** `Authorization` (the link carries its own token), 60 s timeout. Non-2xx is an error. Every failure on `/i/` is the same `404 "Not found\n"` (text/plain). After 60 misses a minute from one IP, everything from it gets 429 with `Retry-After` until the minute is up.

### 5.6 Realtime token: `GET /api/realtime/token?client=mac`

200 →

```json
"data": { "token": "…", "expires": 1797276934000, "ttl": 3600000, "channel": "capture:3f1c…", "host": "main.realtime.ably.net" }
```

| Field | Meaning |
|---|---|
| `token` | Ably token, subscribe-only, for this account's channel |
| `expires` | unix **milliseconds**, by Ably's clock |
| `ttl` | milliseconds the token lasts from now (3,600,000). **Time refreshes from this with the local clock.** |
| `channel` | `capture:` + 32 hex chars |
| `host` | `main.realtime.ably.net` |

Errors: 400 `invalidField` (bad `client`), 401, 429 `rateLimited` (300 successful tokens per account per hour, shared by every tab and device; failures don't count), 503 `realtimeUnavailable`.

> **Server change needed for Windows.** `controller/api/realtime/token.php` accepts only `client=web` or `client=mac`; anything else is 400 "client must be web or mac." The value becomes the Ably `clientId` prefix (`windows-1a2b3c4d`). Add `windows` there and to swagger's enum (`/api/realtime/token` parameter `client`). It has to be done from Pete's Mac session (windows/CLAUDE.md). Until then, a Windows build can send `client=mac` as a stopgap, but say so in the plan.

### 5.7 Health: `GET /api/health`

200 `data: {ok: true}`, no auth. The Mac doesn't call it. It's handy for a "can I reach the API" check.

### 5.8 Settings: `GET /api/settings`, `PATCH /api/settings`

Not used by the Mac (there's no share-by-default toggle in its UI). `data: { shareByDefault: bool }`. PATCH with `{"shareByDefault": true|false}` publishes `settings.updated`. It applies only to captures uploaded from then on.

### 5.9 Endpoints the Mac doesn't call

| Endpoint | Result | Realtime event |
|---|---|---|
| `DELETE /api/capture/{publicId}` | 200 `{ok: true}`, 404 `notFound`. Removes the files and every link. | `capture.deleted` |
| `POST /api/capture/{publicId}/revoke` | 200 `Capture` with new private links; old ones stop working | `capture.updated` |
| `POST /api/capture/from-url` `{url}` | The server fetches the image. 201/200 like upload; 422 `urlRefused`, 502 `fetchFailed`, 429 (120/h, 3 at once). The Mac downloads addresses itself instead (BEHAVIOR.md §14). | `capture.created` |
| `GET /api/device`, `DELETE /api/device/{id}` | §3 | — |

If Windows adds a local "Delete" action, call `DELETE /api/capture/{publicId}` and expect your own `capture.deleted` to echo back. Removing an already-removed record is a no-op.

---

## 6. Realtime (Ably over SSE)

No Ably SDK: a plain HTTP GET that reads `text/event-stream`.

### 6.1 Connecting

```
GET https://{host}/sse?v=1.2&channels={channel}&accessToken={token}&enveloped=false[&lastEvent={id}]
Accept: text/event-stream
```

- `host`, `channel` and `token` come from the token response.
- The query values are percent-encoded with the URL-query-allowed set **minus `& = + ? #`** (`RealtimeClient.escape`). `channel` contains `:`, which may stay as is.
- `lastEvent` is added only when the previous connection received an event with an `id` **less than 120 s ago** (`resumeWithin`). Ably then replays what was missed.
- Status other than 200 counts as a failed connection.
- **Idle timeout: 90 s.** Ably sends `:` keepalive comments about every 15 s, so 90 s of silence means the line is dead. Treat it as a failure.

### 6.2 Reading the stream

Parse SSE yourself (`SSEParser.swift`, `SSEParserTests.swift`):

- Split on `\n` and strip a trailing `\r`. **Keep blank lines:** a blank line ends a message. (The Mac had to split bytes by hand because Apple's line reader drops blank lines. Watch for the same thing with `StreamReader.ReadLineAsync`, which does keep them.)
- A line starting with `:` is a comment (keepalive). Ignore it.
- `field: value`, with one leading space after the colon removed. A line with no colon is a field with an empty value.
- `id` sets the last id, which **carries over** to later messages until changed. `event` sets the event name, default `message`. `data` lines are joined with `\n`. Other fields are ignored.
- On a blank line: if there's data, emit `{id, event, data}`; then reset `event` and `data` (but not `id`). A blank line with no data emits nothing.

Then:

| SSE event | Action |
|---|---|
| `message` | `data` is the JSON event (§6.3). Record `lastEvent = (id, now)` for any message with an id. |
| `error` | `data` is JSON with `code`. **40140–40149** = token expired or invalid → token ending. Anything else → failed ending. Close the stream either way. |

### 6.3 Event shapes

`enveloped=false` delivers only `data`, so the type is inside it:

```json
{ "type": "capture.created", "publicId": "7fKq2ZxN9mWb4RtY" }
{ "type": "capture.updated", "publicId": "7fKq2ZxN9mWb4RtY" }
{ "type": "capture.deleted", "publicId": "7fKq2ZxN9mWb4RtY" }
{ "type": "settings.updated" }
```

Validation (`RealtimeEvent.parse`, pinned by the parameterised test in `SSEParserTests`):
- unknown `type`, or JSON that doesn't parse → ignore;
- `capture.*` without a `publicId` of exactly 16 ASCII letters/digits → ignore;
- `settings.updated` → accepted with no publicId (the Mac does nothing with it).

Events carry no capture data. Fetch it with `GET /api/capture/{id}`.

Who publishes:

| Event | Published by |
|---|---|
| `capture.created` | new upload (201, not 200), from-url |
| `capture.updated` | PATCH with changes, revoke |
| `capture.deleted` | DELETE |
| `settings.updated` | PATCH settings with `shareByDefault` |

### 6.4 Reconnect, backoff and token refresh (`RealtimeClient.run`, `RealtimeClientTests`)

Loop until cancelled or signed out:

1. **Get a token.**
   - 401 → **stop** the client for good (signed out; it starts again on sign-in).
   - Any other error → back off (step 5) and retry.
2. **Connect** (§6.1). Once the stream is open, call `onConnect(isReconnect)`; `isReconnect` is false only for the first successful connection. **Every connect triggers a catch-up** (§6.5).
3. **Refresh time:** `refreshAt = fetchedAt + ttl/1000 − 60 s`, by the **local clock** (fall back to `expires/1000 − 60 s` if `ttl` is missing). Check it as each line arrives. Once passed, end the connection as a *token* ending. Keepalives every ~15 s make the check timely.
4. **Ending:**
   - If the connection lived **≥ 60 s** (`stableAfter`), reset the backoff attempt to 0.
   - *Token* ending on a connection that lived **≥ 10 s** (`tokenRetryAfter`) → reconnect at once with a new token, attempt reset to 0.
   - *Token* ending on a younger connection, or any *failed* ending (error event, network error, non-200, stream closed) → back off.
5. **Backoff:** wait `min(2^attempt, 60)` seconds, then attempt += 1. So 1, 2, 4, 8, 16, 32, 60, 60… (`networkErrorsBackOff1_2_4ThenCapAt60`).

Waking from sleep needs nothing special. The dead stream fails, or the idle timeout fires, and the loop reconnects. The Mac also kicks the upload queue on wake.

### 6.5 Applying events, catch-up and the own-upload echo

This is client behaviour, specified in BEHAVIOR.md §13. In short:

- `capture.created` → wait **3 s**, then skip it if any local record already has that publicId. Otherwise `GET /api/capture/{id}` and download `privateUrl` (at most **2 downloads at once**). Skip it if the pixels are already stored or being ingested, or the id was deleted meanwhile. Otherwise store it as source `remote`, status `uploaded`.
- `capture.updated` → `GET /api/capture/{id}` and save it over every local record with that publicId.
- `capture.deleted` → remove every local record with that publicId and its files at once, and remember the id (last 200) so a download already under way can't bring it back.
- **Own uploads echo back:** the server's `capture.created` for this device's own upload can arrive *before* the upload's HTTP response. Hence the 3 s settle and the pixel-hash check. When an upload finishes, any `remote` record with the same publicId is removed.
- **Catch-up** after every (re)connect: `GET /api/captures?limit=20`, then reconcile (BEHAVIOR.md §13.4).

---

## 7. Limits a client can hit

| Limit | Value | Source |
|---|---|---|
| Upload size | **25 MB = 26,214,400 bytes** (`MAX_UPLOAD_BYTES`); a request body over 26 MB is refused before reading | `api/config/baseConfig.php`, `capture/POST.php` |
| Image dimensions | ≤ 20,000 px on a side and ≤ 50,000,000 pixels (else 413 `tooLarge`) | `ImageProcessor.php` |
| Accepted upload formats | PNG, JPEG, HEIC, TIFF stored as sent; WebP, GIF (first frame), AVIF stored as PNG (JPEG if that PNG would pass 25 MB). SVG never. **The Mac only ever sends PNG or JPEG** (BEHAVIOR.md §5). | `capture/POST.php`, api/CLAUDE.md |
| `meta` field | ≤ 1 MB raw (else 413 `invalidField`); field limits as in §5.1 | `capture/POST.php`, `Capture::normalizeContext` |
| Failed sign-ins | 10 per IP and 10 per email per 15 min → 429 `rateLimited` | `Auth::signInOrFail` |
| Realtime tokens | 300 successful per account per hour, all clients together → 429 | `realtime/token.php` |
| `from-url` | 120 per account per hour, 3 at once | `capture/fromUrl.php` |
| Image-link misses | 60 404s per IP per 60 s → 429 on every `/i/` request for the rest of the minute | `controller/image.php` |
| List page size | `limit` clamped to 1–100 | `Capture::listForUser` |
| Uploads | **no rate limit** | — |
| Device name | 100 bytes, or the server stores "Mac" | `device/POST.php` |

> **Gotcha:** the Mac maps every `tooLarge` to "Too large to upload (25 MB limit).", including the pixel-count case. The client already re-encodes anything over 25 MB, so the case a user can actually hit is a huge image under 25 MB that's over 20,000 px on a side. Windows could show the server's `errorMessage` for `tooLarge` instead. It's better copy, but it differs from the Mac, so check with Pete.

---

## 8. Swagger vs server: summary

| Topic | swagger.yaml | Server (truth) |
|---|---|---|
| Device `name` over 100 | `maxLength: 100` (implies rejection) | Stored as "Mac", no error |
| Upload meta field limits | `maxLength`s listed (the Swift comment says over-limit → 400) | Silently cut; over-long tags dropped; only meta > 1 MB is an error (413 `invalidField`) |
| Upload 413 | `tooLarge` only | Also `invalidField` (meta) and `tooLarge` for pixel limits |
| `Retry-After` on 429 | not mentioned | Not sent by the JSON API (only by `/i/`) |
| `client` param | enum `web, mac` | Same; **Windows needs `windows` added** |
| `limit` on list | `minimum: 1, maximum: 100` | Clamped, not rejected |
| Upload `existing` | 200 with `existing: true` | Same, and no realtime event for it |
| CaptureMeta `kind` default | `screenshot` | Same; an unknown value also becomes `screenshot` |
