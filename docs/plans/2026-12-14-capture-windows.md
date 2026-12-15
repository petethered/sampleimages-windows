# Capture for Windows, Phases 0–1: Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A signed-in Windows tray app that turns every copied image and every new file in the Screenshots folder into an uploaded capture, with the Mac's flyout, copy actions, HUD and settings. This plan covers the skeleton (Phase 0) and the MVP (Phase 1).

**Architecture:** `Capture.Core` (net10.0, no Windows APIs) holds ports of the Mac's CaptureCore logic and tests: API client, store, queue, filter, link policy, AI paste and engine. Everything OS-bound sits behind interfaces declared in Core. `Capture.App` (WPF, net10.0-windows10.0.19041.0) implements those interfaces with Win32/WIC/Credential Manager and hosts the tray, flyout, HUD and settings. Core's tests are ports of the Swift tests, with the same class and test names.

**Tech Stack:** .NET 10 / C# 14, WPF, H.NotifyIcon.Wpf, CommunityToolkit.Mvvm, Microsoft.Windows.CsWin32 (P/Invoke generation), System.Text.Json source generation, xUnit v3, Microsoft.Extensions.TimeProvider.Testing (`FakeTimeProvider`).

**Spec:** `windows/docs/SPEC.md`, with `windows/docs/BEHAVIOR.md` (behaviour and exact copy), `API.md`, `PORTING.md` and `DESIGN.md`. Background: `windows/CLAUDE.md`. Each Swift test file named below is the exact spec for its C# test class.

## Decisions (confirmed with Pete, 2026-12-14)

| # | Decision |
|---|---|
| 1 | Windows is a goal now. |
| 2 | C# on .NET 10, WPF, H.NotifyIcon. |
| 3 | No image tags in v1: `tags: []`. |
| 4 | Ctrl+Shift+4 opens Snipping Tool (`ms-screenclip:`). That's Phase 4, but the Phase 1 engine already takes a `markedScreenshot` hint and keeps the hotkey logic. |
| 5 | Signing: Azure Artifact Signing (settled; Phase 5). |
| 6 | x64 + ARM64. CI tests both from Phase 0. |
| 7 | Add a device `platform` field on the API (Mac session). Until then Windows sends the device name `Windows · <machine name>`, cut to 100 bytes. |
| — | Screenshots folder **Auto** = watch whenever the folder exists (rechecked every 60 s). |
| — | Folder files: **any new file with an image extension** counts (`.png .jpg .jpeg .bmp .gif .tif .tiff .heic .webp`). |
| — | `tooLarge` always shows "Too large to upload (25 MB limit).", as on the Mac. |

Choices this plan makes (Pete can overturn any of them in review):

- **`records.json` dates are unix seconds** (a JSON number with fractional part), not Apple's 2001-based seconds. Key names, uppercase UUIDs, omitted nulls and the `{"failed":{"_0":"…"}}` status shape match the Mac.
- **Time** comes through .NET's `TimeProvider`, not a custom `IClock`. Tests use `FakeTimeProvider`.
- **Image decoding is an App concern.** The Mac's `ImageNormalizer` lives in CaptureCore. Here it's `IImageNormalizer` in Core, with WIC in App. Core's engine tests use `FakeNormalizer` (Task 9), so they stay platform-free. The real normalizer's tests (`ImageNormalizerTests`) run in `Capture.App.Tests`.
- **Default excluded apps** are process names compared without `.exe`, case-insensitively: `1Password`, `Bitwarden`, `KeePass`, `KeePassXC`, `Dashlane`, `Enpass`, `NordPass`, `RoboForm`, `CredentialUIBroker`. The settings key stays `excludedBundleIDs` for parity with the Mac. Phase 1 applies the defaults; the editing UI arrives in Phase 2.
- **Snipping Tool detection:** the clipboard owner's process name is `SnippingTool` or `ScreenClippingHost` **(verify in Task 12)**. Then `markedScreenshot = true`.
- **Settings tabs in Phase 1:** Account, Capture and General. The Shortcut tab arrives with the hotkey in Phase 4, so no tab shows a control that does nothing.
- **HUD position:** centred horizontally, 12 px below the top of the work area of the monitor under the cursor (the Mac's placement).
- **Flyout position:** anchored at the cursor position from the tray click, opening away from the taskbar edge and clamped to that monitor's work area.
- **Device name field ("This PC")** is prefilled with `Windows · {Environment.MachineName}`.
- **Realtime is Phase 3.** Phase 1 doesn't port `RemoteSyncTests`, the SSE parser or `RealtimeClient`.

## Global Constraints

- Target `net10.0` (Core, Core.Tests) and `net10.0-windows10.0.19041.0` (App, App.Tests). Nullable on, `TreatWarningsAsErrors`, `LangVersion latest`, `ImplicitUsings` on. All in `windows/Directory.Build.props`.
- Package versions are central in `windows/Directory.Packages.props`. Check each version on NuGet when you add it.
- Core references no Windows API, no WPF and no WinRT. `dotnet test windows/tests/Capture.Core.Tests` must pass on macOS/Linux.
- Each Swift test file gets a C# class with the same name and the same test names in PascalCase. A test that doesn't apply keeps its name with `[Fact(Skip = "mac only: <why>")]`, and one that's deferred gets `[Fact(Skip = "phase N: <why>")]`.
- Never log the device token, OCR text, window titles, URLs or clipboard contents. Log only through `Log` (Task 2). `windows\bin\check.ps1` must stay green.
- Never move, rename, modify or delete a file in the Screenshots folder.
- User-facing strings are copied exactly from BEHAVIOR.md, with only platform words changed ("menu bar" → "tray", "this Mac" → "this PC", "Show in Finder" → "Show in File Explorer", "Keychain" → "Credential Manager").
- Live testing uses only test@example.com (`credentials\capture-test-account.txt`). Delete the test captures and sign the test device out afterwards.
- Never read `credentials\ably.txt`, `b2.txt`, `postmark.txt` or `sparkle-private-key.txt`. (They're on this PC though SETUP.md says they shouldn't be. Pete will remove them.)
- No edits to `api/`, `web/`, `mac/`, nginx, the Bunny zone or sampleimages.com.
- Commits on `main`: a subject and a body, with **no AI attribution trailer** (repo rule; overrides the harness default). Run `windows\bin\check.ps1` before each commit.
- Scripts: cyan progress, green ok, yellow warn, red error, using `bin\lib.ps1`, and they end with the SUMMARY block.

## Review Focus

1. **One snip arrives twice.** Snipping Tool puts a PNG on the clipboard and also auto-saves the same pixels as a file. The user expects one capture. Covered by `SnippingToolPngAndDibHashTheSame` (Task 11) and `ClipboardThenFolderCopyOfSamePixelsMakesOneRecord` (Task 9).
2. **Another app holds the clipboard open.** `OpenClipboard` fails for a moment. The user expects the copy to be captured after a retry, and no crash or freeze if it never opens. Covered by `RetriesWhileClipboardIsBusy` and `GivesUpQuietlyWhenClipboardStaysBusy` (Task 12).
3. **The DIB alpha channel is junk.** Many apps put `CF_DIB`/`CF_DIBV5` with alpha all zero on the clipboard. The user expects an opaque image, not an invisible one. Covered by `DibWithZeroAlphaBecomesOpaque` and `BottomUpDibIsNotFlipped` (Task 11).
4. **The Screenshots folder is missing at launch, or OneDrive moves it.** The user expects watching to start once the folder appears, within 60 s. Covered by `StartsWatchingWhenFolderAppears` (Task 13).
5. **`records.json` is unreadable after a crash or a bad write.** The user expects the app to start with an empty list, not to crash or lose the file. Covered by `CorruptRecordsFileStartsEmptyAndKeepsTheFile` (Task 7).

---

## File structure

```
windows/
  Capture.slnx
  Directory.Build.props
  Directory.Packages.props
  src/Capture.Core/
    Log.cs                      # redacting logger front-end; ILogSink
    Api/ApiClient.cs  ApiModels.cs  ApiException.cs  Multipart.cs  JsonContext.cs
    Store/CaptureRecord.cs  CaptureStatus.cs  LocalStore.cs  UploadQueue.cs
    Clipboard/LinkPolicy.cs  AiPasteFormatter.cs  IClipboardWriter.cs
    Inputs/ClipboardFilter.cs  ClipboardSnapshot.cs  ImageFiles.cs  IClipboardSource.cs  IScreenshotFolder.cs  FrontApp.cs  IContextReader.cs
    Image/IImageNormalizer.cs  IImageAnalyzer.cs
    Auth/ITokenStore.cs
    Hotkey/KeyCombo.cs
    Settings/AppSettings.cs
    System/ILoginItem.cs
    CaptureEngine.cs  HudMessages.cs
  src/Capture.App/
    App.xaml(.cs)  AppModel.cs  NativeMethods.txt
    Platform/FileLogSink.cs  WicImageNormalizer.cs  CredentialTokenStore.cs  LoginItem.cs
             ClipboardListener.cs  ClipboardWriter.cs  ScreenshotFolder.cs  ContextReader.cs  HiddenWindow.cs
    UI/Tokens.xaml  Hud.xaml  Flyout.xaml  LatestCard.xaml  CaptureRow.xaml  SettingsWindow.xaml  PinHintWindow.xaml  TrayIcon.cs
    ViewModels/FlyoutViewModel.cs  CaptureItemViewModel.cs  SettingsViewModel.cs
  tests/Capture.Core.Tests/     # Fakes.cs, Fixtures.cs, one class per Swift test file
  tests/Capture.App.Tests/      # adapter tests, AppModelTests
  bin/live-cleanup.ps1          # Task 19
  docs/API-CHANGES.md           # Task 3
.github/workflows/windows.yml   # Task 3, from windows/ci/windows.yml
```

---

## Phase 0: Prep

### Task 1: Solution skeleton, green check

**Files:**
- Create: `windows/Capture.slnx`, `windows/Directory.Build.props`, `windows/Directory.Packages.props`, the four `.csproj` files, `src/Capture.App/App.xaml(.cs)` (an empty app that exits at once), `tests/Capture.Core.Tests/SmokeTests.cs`, `tests/Capture.App.Tests/SmokeTests.cs`
- Modify: `.gitignore` (add `windows/artifacts/`, `windows/**/bin/`, `windows/**/obj/`), `windows/CLAUDE.md` (replace the open-decisions table with the Decisions table above, and change Status to "Phase 0–1 plan approved; see docs/plans/2026-12-14-capture-windows.md")

**Interfaces:** Produces the four projects and their references: App → Core; Core.Tests → Core; App.Tests → App and Core. `Capture.App` has `<UseWPF>true</UseWPF>`, `<OutputType>WinExe</OutputType>` and `<RuntimeIdentifiers>win-x64;win-arm64</RuntimeIdentifiers>`. Test projects reference `xunit.v3`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk` and `Microsoft.Extensions.TimeProvider.Testing`.

- [ ] **Step 1:** Write `SmokeTests.CoreAssemblyLoads` (asserts `typeof(Capture.Core.Log).Assembly` is not null; add an empty `public static class Log` for now) and `SmokeTests.AppTargetsWindows` (asserts `OperatingSystem.IsWindows()`).
- [ ] **Step 2:** Run `windows\bin\check.ps1`. Expected: `result: OK`, with `tests: Passed!` lines for both test projects. If xUnit v3's runner output doesn't produce `Passed!`/`Failed!` lines, fix the totals regex in `check.ps1` rather than the test setup.
- [ ] **Step 3:** Prove the privacy check bites: add `Log.Info(Token)` to a scratch file, run check.ps1, expect `FAIL` with the line named, then delete the scratch file.
- [ ] **Step 4:** Run `dotnet build windows\Capture.slnx -c Release -r win-arm64`. Expected: success (ARM64 cross-build).
- [ ] **Step 5:** Commit: "Windows: solution skeleton and green check".

### Task 2: Redacting `Log`

**Files:**
- Create: `src/Capture.Core/Log.cs`, `src/Capture.App/Platform/FileLogSink.cs`, `tests/Capture.Core.Tests/LogTests.cs`, `tests/Capture.App.Tests/FileLogSinkTests.cs`

**Interfaces:**
- Produces: `public static class Log { static void Debug/Info/Warn/Error(string template, params object?[] args); static PublicValue Public(object? value); static ILogSink Sink { get; set; } }`, `public readonly record struct PublicValue(object? Value)`, `public interface ILogSink { void Write(LogLevel level, string line); }`. The template uses `{Name}` holes filled in order. Each argument renders as `<private>` unless it's a `PublicValue`, a number, a `bool`, an enum or a `Type`. Those types can't carry user text.
- `FileLogSink(string folder, TimeProvider time)` writes `capture-yyyyMMdd.log` lines `HH:mm:ss.fff LEVEL message` and deletes log files older than 7 days on start.

- [ ] **Step 1: Failing tests:**
  - `LogTests.StringsAreRedactedByDefault`: `Log.Info("upload {Id} for {App}", "abc", "Terminal")` writes `upload <private> for <private>`.
  - `LogTests.PublicAndNumbersShow`: `Log.Info("{N} bytes, {T}", 12345, Log.Public("public.png"))` writes `12345 bytes, public.png`.
  - `LogTests.ExceptionsLogTheirTypeOnly`: an `HttpRequestException("secret url")` renders as `HttpRequestException`.
  - `FileLogSinkTests.RollsDailyAndKeepsSevenDays`: with a `FakeTimeProvider`, files dated 8 days ago are deleted and 6 days ago are kept.
- [ ] **Step 2:** Run `windows\bin\check.ps1 -Filter Log`. Expected: FAIL (types missing).
- [ ] **Step 3:** Implement `Log`, `PublicValue`, `ILogSink` and `FileLogSink`. The default sink is a no-op.
- [ ] **Step 4:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 5:** Commit: "Windows: redacting Log wrapper with a daily file sink".

### Task 3: CI and the API write-up

**Files:**
- Create: `.github/workflows/windows.yml` (copied from `windows/ci/windows.yml`), `windows/docs/API-CHANGES.md`

- [ ] **Step 1:** Copy the CI template unchanged. Check with `gh api repos/petethered/capture-sampleimages/actions/runners` or the docs whether the `windows-11-arm` label is available to a private repo. If it isn't, comment out that matrix row and say why in a comment.
- [ ] **Step 2:** Write `API-CHANGES.md` for the Mac session. It covers two changes, each with the file to change, the exact rule and a test to add:
  - accept `client=windows` in `controller/api/realtime/token.php` and swagger's enum;
  - a device `platform` field (`mac | windows | web`): added to `POST /api/device`, stored in a new column, returned by `GET /api/device`, and shown on the web's Devices list. Note the "Mac" fallback for blank names.
- [ ] **Step 3:** Commit: "Windows: CI workflow and API change requests". **Don't push.** Pushing runs CI on GitHub, so ask Pete at the end of Phase 0 (WAITING ON YOUR GO).

---

## Phase 1: MVP

Core first (Tasks 4–9, about 100 ported tests), then the adapters (10–14), then the UI (15–18), then the live test (19) and review (20).

### Task 4: `AppSettings` and `KeyCombo`

**Files:**
- Create: `src/Capture.Core/Settings/AppSettings.cs`, `src/Capture.Core/Hotkey/KeyCombo.cs`, `tests/Capture.Core.Tests/AppSettingsTests.cs`, `tests/Capture.Core.Tests/KeyComboTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class AppSettings`, with `static AppSettings Load(string path)`, `void Save()`, and the properties `Uri ApiBase`, `bool Paused`, `HotkeyCopies ControlShift4Copies`, `FolderWatchMode FolderWatch`, `IReadOnlyList<string> ExcludedBundleIDs`, `KeyCombo? Hotkey`, `SettingsTab SettingsTab`, plus `static readonly IReadOnlyList<string> DefaultExcludedApps`.
  - Enums `HotkeyCopies { DefaultLink, ShareLink, AiPaste }`, `FolderWatchMode { Auto, On, Off }` and `SettingsTab { Account, Capture, Shortcut, General }`. They serialize camelCase: `defaultLink`, `auto`…
  - `public readonly record struct KeyCombo(ModifierKeys Modifiers, int VirtualKey)`, with `[Flags] enum ModifierKeys { Control=1, Alt=2, Shift=4, Windows=8 }`, `string Display` ("Ctrl+Shift+4"; order Ctrl, Alt, Shift, Win, then the key), `bool IsValid` (needs Control, Alt or Windows), and `static KeyCombo Default` (Ctrl+Shift, `0x34`).
  - `settings.json` keys are the BEHAVIOR §10 keys. A missing `hotkey` means the default; `"hotkey": ""` means off (`Hotkey == null`).
- [ ] **Step 1:** Port `AppSettingsTests` (`FreshDefaults`, `DefaultsAreSpecValues` asserting `DefaultExcludedApps` equals the list in Decisions, `RoundTrips`, `ApiBaseOverride`) and `KeyComboTests` (`DisplayControlShift4` → "Ctrl+Shift+4"; `DisplayOrderIsControlOptionShiftCommand` → "Ctrl+Alt+Shift+Win+A"; `CodableRoundTrip`; `RequiresModifier`; `FromKeyEvent` Skip "phase 4: recorder"; `SettingsHotkeyDefaultsAndPersists`, including the empty-means-off case). Add `UnreadableFileGivesDefaults`.
- [ ] **Step 2:** Run `windows\bin\check.ps1 -Filter Settings`, then `-Filter KeyCombo`. Expected: FAIL.
- [ ] **Step 3:** Implement. Write `Save()` atomically: temp file, then `File.Move(tmp, path, overwrite: true)`.
- [ ] **Step 4:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 5:** Commit: "Windows: settings and key combo (ports AppSettingsTests, KeyComboTests)".

### Task 5: `LinkPolicy` and `AiPasteFormatter`

**Files:**
- Create: `src/Capture.Core/Clipboard/LinkPolicy.cs`, `src/Capture.Core/Clipboard/AiPasteFormatter.cs`, `src/Capture.Core/Api/ApiModels.cs` (the `CaptureMeta`, `CaptureKind`, `RemoteCapture` and `RemoteContext` records only), `tests/Capture.Core.Tests/LinkPolicyTests.cs`, `tests/Capture.Core.Tests/AIPasteFormatterTests.cs`

**Interfaces:**
- Produces:
  - `LinkPolicy`: `static TimeSpan RefreshAfter` (24 h) and `MinimumLife` (7 d), `static bool NeedsRefresh(DateTimeOffset? fetchedAt, DateTimeOffset now)`, `static DateTimeOffset? Expiry(string privateUrl)`, `static bool SafeToCopy(string url, bool shared, DateTimeOffset now)`.
  - `AiPasteFormatter.Format(CaptureMeta meta, CaptureKind kind, DateTimeOffset createdAt, string link, TimeZoneInfo zone)`.
  - `CaptureMeta(CaptureKind Kind, long CreatedAt, string? App, string? Window, string? Url, string Ocr, IReadOnlyList<string> Tags, string? Filename)`, with `CaptureMeta Truncated()` (limits from API.md §5.1). `enum CaptureKind { Screenshot, Clipboard }`. `RemoteCapture(string PublicId, string Url, string ShareUrl, string PrivateUrl, bool Shared, long CreatedAt, CaptureKind? Kind, RemoteContext? Context)`.
- [ ] **Step 1:** Port both test files with the Swift names and exact strings. `AIPasteFormatterTests.FullBlock` expects the BEHAVIOR §8.1 example byte for byte with `zone = TimeZoneInfo.Utc`. `OcrTrimmedTo500WithEllipsis` asserts length 501, ending in `…` (U+2026).
- [ ] **Step 2:** Run `-Filter LinkPolicy` and `-Filter AIPaste`. Expected: FAIL.
- [ ] **Step 3:** Implement. Format the time as `yyyy-MM-dd HH:mm` with `CultureInfo.InvariantCulture` after `TimeZoneInfo.ConvertTime`. Join lines with `\n`.
- [ ] **Step 4:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 5:** Commit: "Windows: link policy and AI paste formatter".

### Task 6: API client and multipart

**Files:**
- Create: `src/Capture.Core/Api/ApiClient.cs`, `ApiException.cs`, `Multipart.cs`, `JsonContext.cs`; `tests/Capture.Core.Tests/Fakes.cs` (`StubHandler`), `APIClientTests.cs`, `MultipartTests.cs`

**Interfaces:**
- Consumes: `CaptureMeta`, `RemoteCapture` (Task 5).
- Produces:
  - `public interface ICaptureApi`, with:
    - `Task<SignInResult> SignInAsync(string email, string password, string deviceName, CancellationToken ct = default)`
    - `Task<UploadResult> UploadAsync(byte[] file, string mime, string filename, CaptureMeta meta, CancellationToken ct = default)`
    - `Task<RemoteCapture> GetCaptureAsync(string publicId, CancellationToken ct = default)`
    - `Task<RemoteCapture> SetSharedAsync(string publicId, bool shared, CancellationToken ct = default)`
    - `Task<Account> MeAsync(CancellationToken ct = default)`
  - `record SignInResult(string Token, bool EmailVerified)`, `record UploadResult(RemoteCapture Capture, bool Existing)`, `record Account(string Email, bool EmailVerified)`.
  - `ApiClient(HttpMessageHandler handler, Uri apiBase, Func<string?> token)` implements `ICaptureApi`. `static string Prefix(string s, int maxUtf8Bytes)` cuts on whole text elements.
  - `ApiException(ApiErrorKind kind, int? status = null, string? serverMessage = null, int? retryAfter = null)`, with `bool IsPermanent` and `bool IsTransient`. `enum ApiErrorKind { InvalidLogin, Unauthorized, EmailNotVerified, TooLarge, UnsupportedType, InvalidField, RateLimited, Rejected, Server, Network }`.
  - `Multipart.Build(string boundary, CaptureMeta meta, byte[] file, string filename, string mime) → byte[]`. It builds the bytes by hand to match the Mac's layout exactly, rather than with `MultipartFormDataContent`, because `MultipartTests.multipartLayout` pins the bytes.
- [ ] **Step 1:** Port `APIClientTests` (every test, including the parameterised error table, `Permanence`, `MetaTruncation`, `Unreadable2xxIsPermanent`, `LongDeviceNameCutTo100Bytes`) and `MultipartTests`. `StubHandler` returns queued `(status, body, headers)` replies or throws `HttpRequestException`, and records method, path, headers and body. Add `SignInSendsWindowsDeviceNameWhenBlank`: a blank `deviceName` sends `Windows · {MachineName}`.
- [ ] **Step 2:** Run `-Filter APIClient`, `-Filter Multipart`. Expected: FAIL.
- [ ] **Step 3:** Implement on `HttpClient`, with timeouts of 15 s (calls) and 60 s (upload), `Accept: application/json` and Bearer only when a token exists. Map errors by `errorType` first, then status (API.md §2). Use a camelCase source-generated `JsonContext` that omits nulls.
- [ ] **Step 4:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 5:** Commit: "Windows: API client and multipart (ports APIClientTests, MultipartTests)".

### Task 7: `CaptureRecord` and `LocalStore`

**Files:**
- Create: `src/Capture.Core/Store/CaptureRecord.cs`, `CaptureStatus.cs`, `LocalStore.cs`; `tests/Capture.Core.Tests/LocalStoreTests.cs`, `Fixtures.cs`

**Interfaces:**
- Produces:
  - `enum CaptureSource { Clipboard, Folder, Hotkey, Remote, Dropped }`.
  - `abstract record CaptureStatus` with `Queued`, `Uploading`, `Uploaded`, `Failed(string Message)` and `Held(string Message)` (static instances for the first three), and a converter to `{"queued":{}}` / `{"failed":{"_0":"…"}}`.
  - `sealed record CaptureRecord(Guid Id, DateTimeOffset CreatedAt, CaptureKind Kind, CaptureSource Source, CaptureMeta Meta, string PixelHash, string ImageFile, string ThumbFile, string Mime, CaptureStatus Status, RemoteCapture? Remote = null, DateTimeOffset? RemoteFetchedAt = null, DateTimeOffset? CopyUrlWhenUploadedBy = null)`, with `bool IsPending`. Dates are serialized as unix seconds (fractional); `Id` as an uppercase string.
  - `LocalStore`:
    - `static Task<LocalStore> OpenAsync(string root)`;
    - `IReadOnlyList<CaptureRecord> Records` (newest first);
    - `CaptureRecord? Find(Guid id)`, `CaptureRecord? FindByPixelHash(string hash)`;
    - `Task AddAsync(CaptureRecord r, byte[] image, byte[] thumb)`;
    - `Task<CaptureRecord?> UpdateAsync(Guid id, Func<CaptureRecord, CaptureRecord> change)`;
    - `Task RemoveAsync(Guid id)`;
    - `string ImagePath(CaptureRecord r)`, `string ThumbPath(CaptureRecord r)`;
    - `const int Keep = 50`.

    Writes are serialized by one `SemaphoreSlim`.
  - `Fixtures.Record(...)`: a record builder with sensible defaults, for the later tasks.
- [ ] **Step 1:** Port `LocalStoreTests` (`PersistsAcrossReload`, `NewestFirst`, `PrunesToFiftyKeepsUnuploaded`, `FindsByPixelHash`, `UpdatePersists`, `QueuedSurvivesRestart`). Add:
  - `RecordsJsonShape`: one encoded record has `"status":{"failed":{"_0":"x"}}`, an uppercase id, no `remote` key when null, and a numeric `createdAt`;
  - **`CorruptRecordsFileStartsEmptyAndKeepsTheFile`**: `records.json` containing `{not json` → `OpenAsync` succeeds, `Records` is empty, and the bad file is renamed to `records.json.bad`.
- [ ] **Step 2:** Run `-Filter LocalStore`. Expected: FAIL.
- [ ] **Step 3:** Implement. Save atomically (temp + `File.Move` overwrite). Prune on every add, never pending records. A remove deletes only `images/<file>` and `thumbs/<file>` inside the root. On load, `Uploading` becomes `Queued`.
- [ ] **Step 4:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 5:** Commit: "Windows: capture records and local store (ports LocalStoreTests)".

### Task 8: `UploadQueue`

**Files:**
- Create: `src/Capture.Core/Store/UploadQueue.cs`, `tests/Capture.Core.Tests/UploadQueueTests.cs`; add `FakeApi : ICaptureApi` to `Fakes.cs` (scripted replies per call, with a record of the calls)

**Interfaces:**
- Consumes: `LocalStore`, `ICaptureApi`, `ApiException`.
- Produces: `UploadQueue(LocalStore store, ICaptureApi api, TimeProvider time)`, with:
  - `Task RunAsync(Func<CaptureRecord, Task> onChange, CancellationToken ct)`: drains at start, on `Kick()`, and every 5 min (which also requeues held records);
  - `void Kick()` (it also ends a backoff wait and resets the attempt count);
  - `void ResumeAfterSignIn()`;
  - `Task RetryAsync(Guid id)`;
  - `Task RequeueHeldAsync()`;
  - `bool SignedOut { get; }`;
  - `static TimeSpan Backoff(int attempt, int? retryAfter)`;
  - `static string Message(ApiException e)`;
  - `const int ServerErrorCap = 8`.
- [ ] **Step 1:** Port all of `UploadQueueTests` (`UploadsInOrder`, `BacksOffThenSucceeds`, `BackoffCapsAtFiveMinutesAndHonoursRetryAfter`, `EmailNotVerifiedHolds`, `HeldGoesBackToQueuedOnWake`, `UnauthorizedStopsAndKeepsQueued`, `TooLargeFailsWithoutRetry`, `RetryRequeuesFailed`, `ReportsEachChange`, `KickCutsBackoffShort`, `PersistentServerErrorFailsAndQueueMovesOn`, `NetworkErrorsDontCountTowardTheCap`, `RequeueHeldPutsHeldBack`). Advance time with `FakeTimeProvider.Advance`. The messages are the exact strings from BEHAVIOR §7.1.
- [ ] **Step 2:** Run `-Filter UploadQueue`. Expected: FAIL.
- [ ] **Step 3:** Implement. Wait with `Task.Delay(d, time, ct)`, linked to a kick `CancellationTokenSource`.
- [ ] **Step 4:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 5:** Commit: "Windows: upload queue (ports UploadQueueTests)".

### Task 9: `ClipboardFilter` and `CaptureEngine`

**Files:**
- Create: `src/Capture.Core/Inputs/ClipboardFilter.cs`, `ClipboardSnapshot.cs`, `ImageFiles.cs`, `FrontApp.cs`, `IContextReader.cs`, `IClipboardSource.cs`, `IScreenshotFolder.cs`; `src/Capture.Core/Image/IImageNormalizer.cs`, `IImageAnalyzer.cs`; `src/Capture.Core/Clipboard/IClipboardWriter.cs`; `src/Capture.Core/Auth/ITokenStore.cs`; `src/Capture.Core/System/ILoginItem.cs`; `src/Capture.Core/CaptureEngine.cs`, `HudMessages.cs`; tests `PasteboardFilterTests.cs`, `CaptureEngineTests.cs`; add `FakeNormalizer`, `FakeWriter` and `FakeContext` to `Fakes.cs`

**Interfaces:**
- Produces (the OS seams, implemented in Tasks 10–14):
  - `record ClipboardSnapshot(IReadOnlySet<string> Formats, IReadOnlyList<string> Files, string? ForegroundProcess, string? OwnerProcess, uint? CanIncludeInClipboardHistory, uint? CanUploadToCloudClipboard)`.
  - `ClipboardFilter`:
    - `static ClipboardDecision Decide(ClipboardSnapshot s, IReadOnlyList<string> excludedApps)`;
    - `abstract record ClipboardDecision` with `ReadFile(string Path)`, `ReadFormat(string Format)` and `Skip(string Reason)`;
    - constants `Png = "PNG"`, `DibV5 = "CF_DIBV5"`, `Dib = "CF_DIB"`, `HDrop = "CF_HDROP"`, `ExcludeMonitor = "ExcludeClipboardContentFromMonitorProcessing"`, `SelfMarker = "Capture.Own"`;
    - `static bool IsSnippingTool(string? process)`.
  - `ImageFiles.IsImageExtension(string path)`: the extension list in Decisions; PDF is never an image.
  - `record FrontApp(string ProcessName, string? DisplayName, string? WindowTitle)`.
  - `interface IContextReader { FrontApp? Frontmost(); Task<CaptureContext> ReadAsync(FrontApp? app, CancellationToken ct); }`, with `record CaptureContext(string? App, string? Window, string? Url)`.
  - `interface IImageNormalizer { NormalizedImage? Normalize(byte[] data); byte[] Thumbnail(byte[] normalized); byte[] ToPng(byte[] data); }`, with `record NormalizedImage(byte[] Data, string Mime, string Ext, int Width, int Height, string PixelHash, bool IsScreenshot)`.
  - `interface IImageAnalyzer { Task<ImageAnalysis> AnalyzeAsync(byte[] image, CancellationToken ct); }`, with `record ImageAnalysis(string Ocr, IReadOnlyList<string> Tags)` and `sealed class NoAnalysis : IImageAnalyzer` (Phase 1: `""`, `[]`).
  - `interface IClipboardWriter { void WriteText(string text); void WritePng(byte[] png); }`.
  - `interface ITokenStore { string? Read(); void Save(string token); void Delete(); }`.
  - `interface ILoginItem { bool IsEnabled { get; } void SetEnabled(bool on); }`.
  - `interface IClipboardSource { event Action<CopiedImage> ImageCopied; bool Paused { get; set; } }`, with `record CopiedImage(byte[] Data, FrontApp? App, bool MarkedScreenshot)`.
  - `interface IScreenshotFolder { event Action<string> FileAppeared; string? Path { get; } bool Watching { get; } void Apply(FolderWatchMode mode); }`.
- Produces (engine):
  - `CaptureEngine(AppSettings settings, LocalStore store, UploadQueue queue, ICaptureApi api, IImageNormalizer normalizer, IImageAnalyzer analyzer, IContextReader context, IClipboardWriter writer, TimeProvider time)`.
  - Members:
    - `IReadOnlyList<CaptureRecord> Records`;
    - `bool SignedIn { get; set; }`;
    - `event Action? RecordsChanged`;
    - `event Action<string>? HudRequested`;
    - `Task ReloadAsync()`;
    - `Task<Guid?> IngestAsync(byte[] data, CaptureSource source, FrontApp? frontmost, string? filename, bool markedScreenshot = false)`;
    - `Task RecordDidChangeAsync(CaptureRecord r)`;
    - `Task HotkeyDeadlinePassedAsync(Guid id)`;
    - `Task CopyImageAsync(Guid id)`, `Task CopyUrlAsync(Guid id)`, `Task CopyShareUrlAsync(Guid id)`, `Task CopyAiPasteAsync(Guid id)`;
    - `IReadOnlyList<CaptureRecord> Search(string query)`;
    - `const int RecentCount = 20`;
    - `static TimeSpan HotkeyCopyWindow` (60 s).
  - Its mutable state (`inFlight`, hotkey deadlines) is guarded by one `lock`. Events fire on any thread, and App marshals them to the Dispatcher.
  - `HudMessages`: every string in BEHAVIOR §9 as `const string`, plus `static string LinksCopied(int n)` and `SignedOut = "Signed out. Sign in again to upload."`.
  - `kind = Screenshot` when `source` is Folder or Hotkey, or `markedScreenshot`, or `normalized.IsScreenshot`.
- [ ] **Step 1:** Port `PasteboardFilterTests.Decide` as a `[Theory]` table on Windows snapshots: one row per Swift case, with Mac markers swapped for the Windows ones. Add rows for:
  - `ExcludeMonitor` present;
  - `CanIncludeInClipboardHistory = 0`;
  - `CanUploadToCloudClipboard = 0`;
  - `SelfMarker`;
  - the marker together with `CF_HDROP` → skip;
  - an excluded process (`1password`, lower-case);
  - one `.png` file → `ReadFile`;
  - two files → skip;
  - a `.pdf` → skip;
  - `PNG` + `CF_DIBV5` → `ReadFormat("PNG")`;
  - `CF_DIBV5` only → `ReadFormat("CF_DIBV5")`;
  - `CF_DIB` only;
  - text only → `Skip("no image")`.
- [ ] **Step 2:** Port `CaptureEngineTests`: all 30 Swift tests, same names. `ScreenshotMarkedClipboardImageIsScreenshot` uses `markedScreenshot: true`. `CopyImagePutsPNG` asserts `FakeWriter` got `normalizer.ToPng` output. Add:
  - **`ClipboardThenFolderCopyOfSamePixelsMakesOneRecord`**: ingest bytes A from the clipboard, then bytes B (different bytes, same `FakeNormalizer` hash) from the folder. Assert one record, and the second call returns the first id.
  - `SnippingToolOwnerMarksScreenshot`: a `ClipboardFilter.IsSnippingTool` table for `SnippingTool`, `ScreenClippingHost`, `notepad` and null.

  `FakeNormalizer` treats input as `"<hash>|<w>x<h>"` UTF-8 text from `Fixtures.Image(hash)`. It returns null for anything else, and `ToPng` prefixes `PNG:`. `FakeContext` returns fixed app/window values.
- [ ] **Step 3:** Run `-Filter PasteboardFilter`, `-Filter CaptureEngine`. Expected: FAIL.
- [ ] **Step 4:** Implement `ClipboardFilter` (order: markers before anything else, excluded app, files only when `CF_HDROP` is present, then `PNG > CF_DIBV5 > CF_DIB`, then skip) and `CaptureEngine` (port `CaptureEngine.swift` except `apply`, `catchUp`, the remote helpers and drops, which come in Phases 3 and 6). Normalise, thumbnail and analyse on `Task.Run`.
- [ ] **Step 5:** Run `windows\bin\check.ps1`. Expected: OK, about 100 Core tests passing.
- [ ] **Step 6:** Commit: "Windows: clipboard filter and capture engine (ports PasteboardFilterTests, CaptureEngineTests)".

### Task 10: Token store, login item, file log wiring

**Files:**
- Create: `src/Capture.App/Platform/CredentialTokenStore.cs`, `LoginItem.cs`, `NativeMethods.txt`; `tests/Capture.App.Tests/TokenStoreTests.cs`, `LoginItemTests.cs`

**Interfaces:**
- Produces:
  - `CredentialTokenStore(string target = "com.meezer.capturesampleimages") : ITokenStore` uses `CredWriteW`/`CredReadW`/`CredDeleteW`, `CRED_TYPE_GENERIC`, user `deviceToken` and `CRED_PERSIST_LOCAL_MACHINE`.
  - `LoginItem(RegistryKey root, string exePath) : ILoginItem`, where `root` is `HKCU` in the app and a scratch subkey in tests. Value name `Capture` under `Software\Microsoft\Windows\CurrentVersion\Run`. `IsEnabled` is false when `…\Explorer\StartupApproved\Run\Capture`'s first byte is odd (disabled in Task Manager).
- [ ] **Step 1:** Write the failing tests:
  - `TokenStoreTests.KeychainRoundTrip`: save, read, delete, read → null, using the target `com.meezer.capturesampleimages.test`;
  - `LoginItemTests.EnableWritesQuotedExePath`;
  - `DisableRemovesValue`;
  - `DisabledInTaskManagerReadsOff`: the StartupApproved bytes `03 00 …` → false;
  - `ReEnablingClearsTaskManagerDisable`: `SetEnabled(true)` writes `02 00 …`.
- [ ] **Step 2:** Run `-Filter TokenStore`, `-Filter LoginItem`. Expected: FAIL.
- [ ] **Step 3:** Implement with CsWin32-generated P/Invoke (list the functions in `NativeMethods.txt`).
- [ ] **Step 4:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 5:** Commit: "Windows: Credential Manager token store and launch at login".

### Task 11: `WicImageNormalizer`

**Files:**
- Create: `src/Capture.App/Platform/WicImageNormalizer.cs`, `tests/Capture.App.Tests/ImageNormalizerTests.cs`, `tests/Capture.App.Tests/ImageFixtures.cs` (draws distinct block images with `WriteableBitmap` and encodes PNG/JPEG/TIFF/BMP/DIB)

**Interfaces:**
- Consumes: `IImageNormalizer`, `NormalizedImage` (Task 9).
- Produces:
  - `WicImageNormalizer : IImageNormalizer`, `const long MaxBytes = 26_214_400`.
  - `static byte[] DibToPng(byte[] dib)` for `CF_DIB`/`CF_DIBV5` bodies (no `BITMAPFILEHEADER`). It honours the height sign (bottom-up when positive) and treats an all-zero alpha channel as opaque.
  - Pixel hash: lowercase hex SHA-256 of `"{w}x{h}:"` + `Pbgra32` pixels, row-major (BEHAVIOR §4.2, BGRA order). `IsScreenshot` is always false; Windows marks screenshots by source.
- [ ] **Step 1:** Port `ImageNormalizerTests`:
  - `PngPassesThroughUnchanged`, `JpegPassesThroughUnchanged`;
  - `TiffBecomesPNG`;
  - `SamePixelsSameHashAcrossFormats`, `DifferentPixelsDifferentHash`;
  - `OversizeFitsUnderCap` (a 6000×6000 noise PNG over 25 MB → JPEG ≤ 26,214,400 bytes);
  - `GarbageThrows` → `Normalize` returns null;
  - `ThumbnailLongEdgeIs240`;
  - `DecodesForAnalysis` (Skip "phase 2: OCR");
  - `MacOSScreenshotMarkerDetected`, `MarkerSurvivesTIFFConversion` (Skip "mac only: no screenshot marker on Windows").

  Add:
  - **`DibWithZeroAlphaBecomesOpaque`**: a 4×4 DIBv5, 32 bpp, alpha 0 → every output pixel's alpha is 255.
  - **`BottomUpDibIsNotFlipped`**: a red top row and a blue bottom row survive a positive-height DIB.
  - **`SnippingToolPngAndDibHashTheSame`**: the same pixels as PNG and as `CF_DIBV5` give equal `PixelHash`.
- [ ] **Step 2:** Run `-Filter ImageNormalizer`. Expected: FAIL.
- [ ] **Step 3:** Implement with `BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)`, frame 0, `FormatConvertedBitmap` to `Pbgra32`, `PngBitmapEncoder`, and `JpegBitmapEncoder` at QualityLevel 90 with the 0.75 scale loop up to 12 times. Thumbnails use JPEG quality 80 at a 240 px long edge.
- [ ] **Step 4:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 5:** Commit: "Windows: WIC image normalizer with DIB handling (ports ImageNormalizerTests)".

### Task 12: Clipboard listener and writer

**Files:**
- Create: `src/Capture.App/Platform/HiddenWindow.cs` (a message-only `HwndSource` that the clipboard, and later the hotkey, share), `ClipboardListener.cs`, `ClipboardWriter.cs`, `ContextReader.cs`; `tests/Capture.App.Tests/PasteboardWatcherTests.cs`, `CaptureContextTests.cs`

**Interfaces:**
- Consumes: `ClipboardFilter`, `ClipboardSnapshot`, `IClipboardSource`, `IClipboardWriter`, `IContextReader`, `AppSettings.ExcludedBundleIDs`.
- Produces:
  - `ClipboardListener(HiddenWindow window, IClipboardAccess access, IContextReader context, Func<IReadOnlyList<string>> excluded) : IClipboardSource`. `IClipboardAccess` (App-internal) is the raw Win32 layer, faked in tests:
    - `bool TryOpen()`, `void Close()`;
    - `uint SequenceNumber`;
    - `ClipboardSnapshot Snapshot(string? foreground)`;
    - `byte[]? Read(string format)`;
    - `IReadOnlyList<string> Files()`.
  - Open retries: 10 tries, 30 ms apart, off the UI thread; then `Log.Warn("clipboard busy, skipped")`.
  - `ClipboardWriter(IClipboardAccess access, ClipboardListener listener) : IClipboardWriter` writes text as `CF_UNICODETEXT`, or PNG as `PNG` + `CF_DIBV5`, plus an empty `Capture.Own`. It then tells the listener the new sequence number to ignore.
  - `ContextReader : IContextReader`: `Frontmost()` = `GetForegroundWindow` → `GetWindowThreadProcessId` → process name, `FileVersionInfo.ProductName` (fallback: process name) and `GetWindowTextW`. `ReadAsync` returns app and window, `Url = null` (Phase 2).
- [ ] **Step 1:** Port `PasteboardWatcherTests` against a `FakeClipboardAccess`:
  - `EmitsOnNewImage`, `IgnoresWhatWasThereAtStart`, `IgnoresSelfWrite`, `IgnoresWhilePaused`;
  - `IgnoresConcealedImage` (`ExcludeMonitor`);
  - `ReadsImageFileURL` (`CF_HDROP` with one `.png` of ≤ 200 MB, read from disk);
  - `MarkedAsSelf`.

  Add **`RetriesWhileClipboardIsBusy`** (`TryOpen` fails 3 times, then succeeds → one event), **`GivesUpQuietlyWhenClipboardStaysBusy`** (always fails → no event, no exception; the next change is still captured) and `SnippingToolOwnerSetsMarkedScreenshot`.
- [ ] **Step 2:** Port `CaptureContextTests`: `NoFrontAppGivesEmpty` runs against a fake. The AppleScript, browser and runner tests get Skip ("mac only: AppleScript" or "phase 2: browser address").
- [ ] **Step 3:** Run `-Filter PasteboardWatcher`, `-Filter CaptureContext`. Expected: FAIL.
- [ ] **Step 4:** Implement: `AddClipboardFormatListener` on the hidden window, `WM_CLIPBOARDUPDATE`, `GetClipboardOwner` → owner process, `RegisterClipboardFormat` for the marker and DWORD formats.
- [ ] **Step 5:** Manual check: run `dotnet run --project windows\src\Capture.App` (a temporary debug build that logs decisions), then:
  - press Win+Shift+S and snip;
  - copy an image in Edge;
  - copy a file in Explorer;
  - copy a password in Bitwarden, if it's installed.

  Note in the commit body the owner process names you saw for Snipping Tool, and update `IsSnippingTool` if they differ.
- [ ] **Step 6:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 7:** Commit: "Windows: clipboard listener and writer, foreground context (ports PasteboardWatcherTests)".

### Task 13: Screenshots folder watcher

**Files:**
- Create: `src/Capture.App/Platform/ScreenshotFolder.cs`, `tests/Capture.App.Tests/FolderWatcherTests.cs`, `ScreenshotSettingsTests.cs`

**Interfaces:**
- Produces: `ScreenshotFolder(Func<string?> locate, TimeProvider time) : IScreenshotFolder`. `locate` is `SHGetKnownFolderPath(FOLDERID_Screenshots)` in the app and a temp folder in tests. Behaviour:
  - a `FileSystemWatcher` on `Created` and `Renamed`;
  - only files created after `Apply` started watching;
  - skip hidden files, and anything `ImageFiles.IsImageExtension` rejects;
  - wait until the size holds for 2 checks 0.5 s apart; drop the file if it vanishes;
  - emit each path once;
  - re-locate every 60 s (`Auto`/`On`: watch if the folder exists; `Off`: stop).

  It opens files only with `FileShare.ReadWrite | FileShare.Delete`, read-only.
- [ ] **Step 1:** Port `FolderWatcherTests`:
  - `StartReportsAMissingFolder` (`Watching == false`);
  - `EmitsScreenshotByName` → any image extension;
  - `EmitsByXattr` (Skip "mac only: xattr");
  - `IgnoresOtherFiles` (`.txt`, `.pdf`, hidden);
  - `IgnoresFilesOlderThanSince`;
  - `WaitsForStableSize`;
  - `NeverModifiesFile` (hash and timestamps unchanged after emit).

  Add **`StartsWatchingWhenFolderAppears`**: `locate` returns a path that doesn't exist; create it, advance 60 s → `Watching`, and a new file is emitted. Also add `OffStopsWatching`. In `ScreenshotSettingsTests`, Skip the macOS-settings tests ("mac only: macOS screenshot settings") and add `AutoWatchesWhenFolderExists`.
- [ ] **Step 2:** Run `-Filter FolderWatcher`, `-Filter ScreenshotSettings`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 5:** Commit: "Windows: Screenshots folder watcher (ports FolderWatcherTests)".

### Task 14: `AppModel`: account, wiring and wake

**Files:**
- Create: `src/Capture.App/AppModel.cs`, `tests/Capture.App.Tests/AppModelTests.cs`
- Modify: `src/Capture.App/App.xaml.cs` (composition root: paths under `%LOCALAPPDATA%\Capture\`, `FileLogSink` into `logs\`, a single-instance mutex `Local\com.meezer.capturesampleimages`)

**Interfaces:**
- Consumes: everything in Tasks 4–13.
- Produces: `partial class AppModel : ObservableObject`, with:
  - observable state: `Account? Account`, `bool SignedIn`, `bool SignInBusy`, `string? SignInError`, `bool Paused`, `TrayState TrayState`;
  - `Task SignInAsync(string email, string password, string deviceName)`, `void SignOut()`;
  - `Task LoadAccountAsync()`, `Task SignOutIfTokenRevokedAsync()`, `Task OnResumeAsync()`;
  - `static string SignInMessage(Exception e)`;
  - `enum TrayState { Idle, Uploading, Warning, Paused }`, `static TrayState ComputeTrayState(bool paused, bool signedIn, IReadOnlyList<CaptureRecord> records)`.
  - It wires `IClipboardSource.ImageCopied` → `engine.IngestAsync(…, CaptureSource.Clipboard, app, null, marked)` and `IScreenshotFolder.FileAppeared` → read bytes → `IngestAsync(…, Folder, Frontmost(), Path.GetFileName(path))`. The queue's `onChange` → `engine.RecordDidChangeAsync`. A 401 → `SignOutIfTokenRevokedAsync`. `SystemEvents.PowerModeChanged` Resume → `OnResumeAsync` (kick the queue, then refresh the account if it's stale).
- [ ] **Step 1:** Failing tests, with fakes for the API, token store, clipboard source and folder:
  - `SignInMessage` as a table with the four strings from BEHAVIOR §12;
  - `SignInSavesTokenAndResumesQueue`;
  - `SignInTrimsEmailAndClearsPasswordOnSuccess`;
  - `TokenSaveFailureSays` → "Couldn't save the sign-in to Credential Manager.";
  - `LaunchOfflineKeepsSignedInOffline` → `Account.Email == ""`;
  - `RevokedTokenSignsOutAfterMeConfirms` (HUD "Signed out. Sign in again to upload.", token deleted);
  - `MeSucceedsAfter401KeepsToken`;
  - `ResumeKicksQueue`;
  - `PausedStopsClipboardAndFolder`;
  - `ComputeTrayState`, as a table of the BEHAVIOR §15 icon rules.
- [ ] **Step 2:** Run `-Filter AppModel`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 5:** Commit: "Windows: app model (sign-in, wiring, wake)".

### Task 15: Tokens, HUD and tray icon

**Files:**
- Create: `src/Capture.App/UI/Tokens.xaml` (every DESIGN.md token, light and dark), `UI/Hud.xaml(.cs)`, `UI/TrayIcon.cs`; `tests/Capture.App.Tests/HudTests.cs`

**Interfaces:**
- Produces:
  - `Hud.Show(string message)`: a capsule, 14 semibold, 16/10 padding, 1.5 s then a 0.3 s fade. A new message restarts the timer. Its extended styles are `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_TRANSPARENT`, and `ShowActivated = false`. Placement as in Decisions.
  - `TrayIcon(AppModel model, Action openFlyout, Action openSettings)`: an H.NotifyIcon `TaskbarIcon`. The glyph comes from `TrayState` via `GeneratedIcon` (Segoe Fluent Icons: camera `E722`, upload `E898`, warning `E7BA`, pause `E769` **(verify the glyphs)**), redrawn when the theme changes. Left-click → flyout. Right-click → Open, Settings…, Quit.
  - The theme comes from `HKCU\…\Themes\Personalize\AppsUseLightTheme`, live via `SystemEvents.UserPreferenceChanged`.
- [ ] **Step 1:** Write the failing tests: `HudTests.NeverActivates` (on an STA thread: show the HUD; its `GWL_EXSTYLE` has `WS_EX_NOACTIVATE`, and the previously active test window stays active) and `SameTextTwiceShowsAgain`.
- [ ] **Step 2:** Run `-Filter Hud`. Expected: FAIL.
- [ ] **Step 3:** Implement. Hook `engine.HudRequested` → `Hud.Show` on the Dispatcher.
- [ ] **Step 4:** Manual check: the tray icon appears and changes when paused; the HUD shows over a full-screen app without stealing typing from Notepad.
- [ ] **Step 5:** Run `windows\bin\check.ps1`, then commit: "Windows: design tokens, HUD and tray icon".

### Task 16: Flyout

**Files:**
- Create: `src/Capture.App/UI/Flyout.xaml(.cs)`, `LatestCard.xaml`, `CaptureRow.xaml`; `ViewModels/FlyoutViewModel.cs`, `CaptureItemViewModel.cs`; `tests/Capture.App.Tests/FlyoutViewModelTests.cs`

**Interfaces:**
- Consumes: `CaptureEngine` (records, search, copy*), `AppModel`, `UploadQueue.RetryAsync`.
- Produces:
  - `FlyoutViewModel`:
    - `string Query`;
    - `CaptureItemViewModel? Latest` (null while searching);
    - `IReadOnlyList<CaptureItemViewModel> Rows`;
    - `Notice? Notice` (`record Notice(string Text, string? ActionLabel, Action? Action)`);
    - `string? EmptyText`;
    - commands `OpenWebApp`, `TogglePause`, `OpenSettings`, `Quit`.
  - `CaptureItemViewModel`:
    - `string AppLine` ("{app}", or "Screenshot"/"Clipboard" by kind; plus " · other device" for remote);
    - `string? WindowLine` (`“{window}”`, curly quotes);
    - `string RelativeTime`;
    - `string StatusText`, `string? FailureText`, `bool CanRetry`, `bool LinksEnabled`;
    - copy commands, each flipping a `Copied…` flag for 1.2 s.
- [ ] **Step 1:** Failing tests:
  - `NoticeOrder`: signed out → "Sign in to upload: captures are queued." plus "Sign in…"; held → "Verify your email to upload. The link in your inbox finishes it." (no button);
  - `EmptyTexts`: "Nothing captured yet. Take a screenshot or copy an image." / "No captures match.";
  - `LatestHiddenWhileSearching`;
  - `NewestTwentyWithoutSearch`;
  - `LinksDisabledUntilUploaded`;
  - `StatusTexts` ("Uploading", "Waiting for sign-in" while signed out, "Uploaded", "Failed", "Waiting");
  - `RemoteSaysOtherDevice`.
- [ ] **Step 2:** Run `-Filter Flyout`. Expected: FAIL.
- [ ] **Step 3:** Implement the view model, then the XAML per DESIGN.md and BEHAVIOR §15:
  - width 380, hero 196 with radius 9, rows 48 with 52×36 thumbnails, list max height 300;
  - Mica/acrylic background;
  - tooltips from BEHAVIOR;
  - closes on deactivate and on Escape;
  - arrows move through rows, Enter does AI paste, Ctrl+C copies the image;
  - positioned as in Decisions.
- [ ] **Step 4:** Manual check against the design canvas (https://claude.ai/artifact/5QwXU5Uhob5Bh4B2FHgqMw) in light and dark, with the taskbar at the bottom and then on the left.
- [ ] **Step 5:** Run `windows\bin\check.ps1`, then commit: "Windows: tray flyout".

### Task 17: Settings window (Account, Capture, General)

**Files:**
- Create: `src/Capture.App/UI/SettingsWindow.xaml(.cs)`, `ViewModels/SettingsViewModel.cs`, `tests/Capture.App.Tests/SettingsViewModelTests.cs`

**Interfaces:**
- Consumes: `AppModel`, `AppSettings`, `IScreenshotFolder`, `ILoginItem`.
- Produces: `SettingsViewModel`, with:
  - `SettingsTab Tab` (persisted);
  - Account: `Email`, `Password`, `DeviceName` (default `Windows · {MachineName}`), `SignInCommand` (disabled while busy or a field is empty; the label reads "Signing in…" while busy), `SignOutCommand`, `StatusLine`;
  - Capture: `CaptureEnabled` (= !Paused), `FolderWatchMode FolderWatch`, `string FolderHint` ("{path} · watching" / "… · not watching", with the home folder as `~`), a read-only `ExcludedApps` list;
  - General: `LaunchAtLogin` (read from `ILoginItem` each time the tab shows), `DataFolder`, `ShowInExplorerCommand`, `Version`.
- [ ] **Step 1:** Failing tests:
  - `SignInDisabledUntilBothFields`;
  - `BusyLabel`;
  - `FolderHintAbbreviatesHome`;
  - `LaunchAtLoginReadsBack` (the fake login item says off after `SetEnabled(true)` → the toggle shows off);
  - `TabIsRemembered`;
  - `AccountCopy`: the BEHAVIOR §10.1 strings with "This PC", the Credential Manager hint "Removes this PC's sign-in from Credential Manager. To remove it from your account too, sign it out on the web under Settings → Devices.", and General's "The newest 50 are kept on this PC; everything is on the web."
- [ ] **Step 2:** Run `-Filter SettingsViewModel`. Expected: FAIL.
- [ ] **Step 3:** Implement: window title "Capture Settings — {Tab}", width 500, label column 132, tabs 70×50, pane height 340, avatar 44 in the accent colour. The Capture tab adds the hint "Pin Capture so it's always in the taskbar corner: drag its icon out of the ^ overflow next to the clock."
- [ ] **Step 4:** Run `windows\bin\check.ps1`, then commit: "Windows: settings window (account, capture, general)".

### Task 18: First run

**Files:**
- Create: `src/Capture.App/UI/PinHintWindow.xaml(.cs)`
- Modify: `App.xaml.cs` (a `firstRunDone` flag in settings.json, so add the key to `AppSettings`)

- [ ] **Step 1:** Write the failing test `AppSettingsTests.FirstRunDoneDefaultsFalseAndPersists`.
- [ ] **Step 2:** Implement. On first launch, show `PinHintWindow`: a XAML drawing of the taskbar corner with the `^` overflow and an arrow dragging the camera icon out, with the text "Capture lives in the taskbar corner. Windows hides new icons behind the ^ arrow: drag the Capture icon next to the clock so it's one click away." and the button "Sign in…", which opens Settings → Account. Set `firstRunDone`.
- [ ] **Step 3:** Run `windows\bin\check.ps1`, then commit: "Windows: first-run pin hint".

### Task 19: Live end-to-end test and cleanup script

**Files:**
- Create: `windows/bin/live-cleanup.ps1`

**Interfaces:** `live-cleanup.ps1 [-WhatIf]`:
- reads the token from Credential Manager (`com.meezer.capturesampleimages`);
- refuses unless `GET /api/me` says `test@example.com`;
- `DELETE /api/capture/{id}` for every publicId in `%LOCALAPPDATA%\Capture\records.json`;
- `DELETE /api/device/{id}` for devices named `Windows · <machine>`;
- deletes the local credential.

It's verbose, ends with the SUMMARY block, and never prints the token.

- [ ] **Step 1:** Write the script, and dry-run it with `-WhatIf` while signed out. Expected: "not signed in", exit 0.
- [ ] **Step 2:** Live run with `test@example.com` (password from `credentials\capture-test-account.txt`). Check each of these:
  - sign in;
  - Win+Shift+S snip → one record (the clipboard copy plus the auto-saved file dedupe), kind screenshot;
  - Win+PrtScn → folder capture;
  - copy an image in Edge → clipboard capture with app "Microsoft Edge" and the window title;
  - Copy URL / Share / AI paste → `curl -s -o NUL -w "%{http_code}"` on the copied link gives 200;
  - airplane mode → captures queue → reconnect → they upload;
  - sleep/resume → the queue kicks;
  - launch at login on/off, checked in Task Manager.
- [ ] **Step 3:** Idle check: `Get-Process Capture` sampled over 120 s idle → CPU < 1 %, working set ≈ ≤ 100 MB. Record the numbers.
- [ ] **Step 4:** Run `windows\bin\live-cleanup.ps1`. Expected: every test capture and the test device deleted (shown in the SUMMARY).
- [ ] **Step 5:** Commit: "Windows: live cleanup script; Phase 1 verified end to end". The body lists the checks and the idle numbers.

### Task 20: Review pass

- [ ] **Step 1:** In one message, dispatch architecture-review, design-consistency and code-organization-naming agents in parallel, REPORT ONLY, over `git diff <phase-0-start>..HEAD -- windows .github`.
- [ ] **Step 2:** Check each finding against the code, apply the valid ones in one pass, and run `windows\bin\check.ps1`. Expected: OK.
- [ ] **Step 3:** Commit: "Windows: Phase 0–1 review fixes". Report to Pete, with the push of `main` (which runs CI on x64 and ARM64) under WAITING ON YOUR GO.
