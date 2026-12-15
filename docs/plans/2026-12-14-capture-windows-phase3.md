# Capture for Windows, Phase 3 (realtime) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Captures made on another device or on the web show up on this PC within seconds. Captures deleted elsewhere disappear, and share and link changes follow. A reconnect catches up on anything missed.

**Architecture:**
- This is a port of the Mac's `Realtime/` folder and the engine's remote-sync half into Capture.Core. All of it is plain .NET (`HttpClient` over SSE, no Ably SDK), so it needs no Windows API.
- The transport sits behind `ISseTransport`, so the reconnect rules are tested with a scripted transport and a fake clock.
- AppModel starts the client when the user is signed in, and stops it on sign-out or a 401.

**Tech Stack:** .NET 10, `HttpClient` streaming, `TimeProvider` (FakeTimeProvider in tests), and xUnit v3.

**Spec:** `windows/docs/SPEC.md` item 10, `windows/docs/API.md` §5.4–5.6 and §6, `windows/docs/BEHAVIOR.md` §13, and `windows/docs/PORTING.md`. The Mac sources are `mac/Sources/CaptureCore/Realtime/*.swift` and `CaptureEngine.swift` (apply, catchUp, addRemote and the rest). The Mac tests are `SSEParserTests`, `RealtimeClientTests` and `RemoteSyncTests`.

## Global Constraints

- **Token:** `GET /api/realtime/token?client=windows`. This is live (API-CHANGES.md).
- **SSE URL:** `https://{host}/sse?v=1.2&channels={channel}&accessToken={token}&enveloped=false[&lastEvent={id}]`. Values are escaped like the Mac's (query-allowed minus `& = + ? #`).
- **Idle timeout:** 90 s.
- **Refresh:** at `fetchedAt + ttl/1000 − 60 s` by the local clock, or `expires/1000 − 60` when `ttl` is missing.
- **Backoff:**
  - waits `min(2^attempt, 60)` s;
  - resets after a connection that lived 60 s or more;
  - a token error on a connection that lived 10 s or more reconnects at once;
  - `lastEvent` is sent within 120 s;
  - a 401 stops the client.
- **Remote sync:**
  - a 3 s echo settle;
  - at most 2 downloads at once;
  - the last 200 deleted ids are remembered;
  - catch-up uses `limit=20`, with the window rules in BEHAVIOR §13.4;
  - own-upload cleanup;
  - `kind` defaults to screenshot.
- **Downloads:** `privateUrl` is fetched without Authorization, with a 60 s timeout.
- **Logging:** never log tokens, the SSE URL (it carries the token), links or OCR text.
- **Screenshots folder:** never touched by remote deletes.

## Review Focus

1. **A dead connection after sleep or Wi-Fi loss.** The 90 s idle timeout must end it, and the loop must reconnect (`IdleStreamTimesOut`).
2. **A token or URL reaching the log through an exception message.** HttpRequestException messages can include the URL, so log the type only (`StreamErrorsLogTypeOnly`, checked by check.ps1 too).
3. **Our own upload's event arriving before the upload's response.** One record results (`OwnUploadEchoBeforeResponseMakesOneRecord`).
4. **Sign-out while a stream is open.** The client stops, and no further remote records are added (`SignOutStopsRealtime`).
5. **A blank SSE line read as end-of-stream.** `StreamReader.ReadLineAsync` returns "" for a blank line and null at the end (`BlankLinesEndMessages`).

---

### Task 1: The SSE protocol and the API calls

**Files:**
- Create in `windows/src/Capture.Core/Realtime/`: `SseParser.cs` (SseMessage, SseParser), `RealtimeEvent.cs` (RealtimeEvent, RealtimeEventKind, RealtimeToken).
- Modify: `Api/ApiClient.cs` (ICaptureApi), `Api/JsonContext.cs`.
- Test: `tests/Capture.Core.Tests/SseParserTests.cs` and `APIClientTests.cs`.

**Interfaces:**
- Produces:
  - `SseMessage? SseParser.Feed(string line)`
  - `RealtimeEvent.Parse(string data)`
  - `ICaptureApi.RealtimeTokenAsync(ct)`
  - `ICaptureApi.RecentCapturesAsync(int limit, ct)`
  - `ICaptureApi.DownloadAsync(string url, ct)`

- [ ] Port SSEParserTests and RealtimeEventTests one to one.
- [ ] Add API tests:
  - `RealtimeTokenAsksForWindows`: the query is `client=windows`.
  - `RecentCapturesAsksForTwenty`
  - `DownloadSendsNoAuthorization`
  - `DownloadNon2xxThrows`
- [ ] Run them and watch them fail. Implement. Run `check.ps1`.
- [ ] Commit "Windows: SSE parser, realtime events and the realtime API calls".

### Task 2: RealtimeClient

**Files:**
- Create: `Realtime/RealtimeClient.cs` (with `ISseTransport`) and `Realtime/HttpSseTransport.cs`.
- Test: `tests/Capture.Core.Tests/RealtimeClientTests.cs`.

**Interfaces:**
- Produces:
  - `RealtimeClient(ICaptureApi api, ISseTransport transport, TimeProvider time, Func<TimeSpan, CancellationToken, Task>? sleep = null)`
  - `Task RunAsync(Func<RealtimeEvent, Task> onEvent, Func<bool, Task> onConnect, CancellationToken ct)`
  - `ISseTransport.OpenAsync(Uri, CancellationToken) → IAsyncEnumerable<string>`

- [ ] Port the twelve RealtimeClientTests. A scripted transport takes lines, advances the clock, and fails on cue.
- [ ] Add transport tests through a fake HttpMessageHandler:
  - `BlankLinesEndMessages`
  - `CarriageReturnsStripped`
  - `Non200Fails`
  - `IdleStreamTimesOut` (with a 200 ms idle setting)
- [ ] Run them and watch them fail. Implement. Run `check.ps1`.
- [ ] Commit "Windows: realtime client (Ably over SSE)".

### Task 3: Remote sync in the engine

**Files:**
- Modify: `CaptureEngine.cs`. Add ApplyAsync, CatchUpAsync, WaitForRemoteWorkAsync, PendingRemoteWork, and own-upload cleanup in RecordDidChangeAsync. The settle delay is a constructor option.
- Test: `tests/Capture.Core.Tests/RemoteSyncTests.cs`, with FakeApi gaining ById, Recent, Downloads, DownloadDelay and PeakDownloads.

- [ ] Port the seventeen RemoteSyncTests with the Mac's names.
- [ ] Run them and watch them fail. Implement. Run `check.ps1`.
- [ ] Commit "Windows: apply realtime events and catch up".

### Task 4: Wiring, the UI and a live check

**Files:**
- Modify: `AppModel.cs`:
  - start realtime when signed in (at launch, and after sign-in);
  - stop it on sign-out or a confirmed 401;
  - expose `Live` (bool);
  - catch up on every connect.
- Modify: `SettingsViewModel` and the XAML. The account row shows "Live updates on" while connected.
- Modify: the flyout row label. A remote record reads "{app} · other device".
- Test: `AppModelTests` (`RealtimeStartsWhenSignedIn`, `SignOutStopsRealtime`) and `FlyoutViewModelTests` (`RemoteRecordsSayWhereTheyCameFrom`).
- [ ] Do the TDD cycle, then run `check.ps1`.
- [ ] Live check with test@example.com:
  - Run the app in a scratch data dir, signed in.
  - With a second device token (a scripted sign-in named "Windows live test upload"), upload a PNG through the API. It should appear in records.json within 10 s.
  - Delete it through the API. It should disappear.
  - Clean up: delete the captures, sign both test devices out, then run live-cleanup.
- [ ] Commit "Windows: live updates from other devices".

### Task 5: Review pass

- [ ] Run the three reviewers in parallel, REPORT ONLY, then make one fix pass, test first.
- [ ] Update windows/CLAUDE.md and the tracker, then pull with rebase and push.
