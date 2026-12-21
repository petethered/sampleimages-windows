# Porting map: Mac → Windows

About 40% of the Mac's `CaptureCore` is plain logic. Port it to `Capture.Core` almost line for line, with its Swift tests as the spec. The rest touches the OS and gets rewritten in `Capture.App`, behind an interface defined in Core.

**Rule:** each Swift test file has a C# test class, and a test that ports a Mac test keeps its name (in PascalCase), so drift between the clients shows up in a diff. A test named for a Mac API is renamed for what it checks on Windows (`KeychainRoundTrip` → `CredentialManagerRoundTrip`). A test that doesn't apply on Windows is left out, not kept as a skipped stub (since the structural refactors of 2026-12-21).

## Pure logic → `Capture.Core` (port with tests)

| Swift (mac/Sources/CaptureCore/) | C# (windows/src/Capture.Core/) | Tests (mac/Tests/CaptureCoreTests/ → tests/Capture.Core.Tests/) |
|---|---|---|
| `API/APIClient.swift` | `Api/ApiClient.cs` (on `HttpClient`, with an injectable `HttpMessageHandler`) | `APIClientTests` |
| `API/APIModels.swift` | `Api/ApiModels.cs` (System.Text.Json, camelCase, source-generated context) | (inside `APIClientTests`) |
| `API/Multipart.swift` | `Api/Multipart.cs`: use `MultipartFormDataContent`; keep the field names and order | `MultipartTests` |
| `Store/CaptureRecord.swift` | `Store/CaptureRecord.cs` | (inside `LocalStoreTests`) |
| `Store/LocalStore.swift` | `Store/LocalStore.cs` (`records.json`, the newest 50, atomic writes: temp + `File.Move` overwrite) | `LocalStoreTests` |
| `Store/UploadQueue.swift` | `Store/UploadQueue.cs` | `UploadQueueTests` |
| `Clipboard/LinkPolicy.swift` | `Clipboard/LinkPolicy.cs` | `LinkPolicyTests` |
| `Clipboard/AIPasteFormatter.swift` | `Clipboard/AiPasteFormatter.cs`: **byte-identical output** | `AIPasteFormatterTests` |
| `Realtime/SSEParser.swift` | `Realtime/SseParser.cs` | `SSEParserTests` |
| `Realtime/RealtimeEvent.swift` | `Realtime/RealtimeEvent.cs` | `RealtimeEventTests` (in `SseParserTests.cs`, as on the Mac) |
| `Realtime/DownloadGate.swift` | a `SemaphoreSlim(2)` in `Engine/RemoteSync.cs` | `RemoteSyncTests.AtMostTwoDownloadsAtOnce` |
| `Realtime/RealtimeClient.swift` (reconnect rules, `URLSessionSSETransport`) | `Realtime/RealtimeClient.cs`, with the transport behind `ISseTransport`; `Realtime/HttpSseTransport.cs` (90 s idle timeout) | `RealtimeClientTests`, `HttpSseTransportTests` |
| `Inputs/PasteboardFilter.swift` (decision logic) | `Inputs/ClipboardFilter.cs`, which takes a neutral `ClipboardSnapshot` (formats present, owner process, markers) | `PasteboardFilterTests` |
| `Inputs/RemoteImageFetcher.swift` (rules) | `Inputs/RemoteImageFetcher.cs`: the same `IsPublicIp` ranges and vectors as the Mac and the API | `RemoteImageFetcherTests` |
| `Inputs/DropReader.swift` / `DropLoader.swift` (decisions) | `Inputs/DropReader.cs`, `DropLoader.cs`, `DropEntry.cs`, `DropItem.cs`, `DroppedImage.cs`; the WPF data object is read by `Platform/DropDataReader.cs` | `DropTests.cs` (`DropReaderTests`, `DropLoaderTests`, `DropIngestTests`), `DropDataReaderTests` |
| `Hotkey/KeyCombo.swift` | `Hotkey/KeyCombo.cs` (modifiers + virtual key; display text "Ctrl+Shift+4") | `KeyComboTests` |
| `Settings/AppSettings.swift` | `Settings/AppSettings.cs` (JSON file instead of UserDefaults; same keys and defaults) | `AppSettingsTests` |
| `CaptureEngine.swift` | `Engine/CaptureEngine.cs`: the orchestration, against interfaces, over `DropBatcher`, `LinkCopier` and `RemoteSync` | `CaptureEngineTests`, `RemoteSyncTests` |
| (tests) `Fakes.swift`, `Fixtures.swift` | `tests/Capture.TestSupport/` (`Fakes/`, one fake per file; `Fixtures.cs`, `TempFolder.cs`, `EngineHarness.cs`) | — |

## OS-bound → `Capture.App` (rewrite behind a Core interface)

| Swift | Windows | Core interface | Notes |
|---|---|---|---|
| `Inputs/PasteboardWatcher.swift` | `Platform/ClipboardListener.cs`: hidden HWND, `AddClipboardFormatListener`, retry `OpenClipboard` | `IClipboardSource` | `PasteboardWatcherTests` → `ClipboardListenerTests` (App tests with fake clipboard snapshots) |
| `Clipboard/ClipboardWriter.swift` | `Platform/ClipboardWriter.cs`: writes PNG + DIB for images and Unicode text for links. Marks own writes (a private format such as `Capture.Own`) so the listener skips them | `IClipboardWriter` | |
| `Inputs/FolderWatcher.swift` + `ScreenshotSettings.swift` | `Platform/ScreenshotFolder.cs`: `SHGetKnownFolderPath(FOLDERID_Screenshots)` + `FileSystemWatcher`; wait until the file stops growing | `IScreenshotFolder` | `FolderWatcherTests`, `ScreenshotSettingsTests` |
| `Inputs/InteractiveCapture.swift` | `Platform/SnipLauncher.cs` (`ISnipLauncher`: `Process.Start("ms-screenclip:")`), and `Hotkey/SnipSession.cs` in Core: the next Snipping Tool copy within 60 s is the snip | `ISnipLauncher` | `SnipSessionTests`, `AppModelHotkeyTests` |
| `Hotkey/GlobalHotkey.swift` | `Platform/GlobalHotkey.cs`: `RegisterHotKey` on the hidden HWND | `IGlobalHotkey` | |
| `Image/ImageAnalyzer.swift` (Vision OCR) | `Platform/WindowsOcr.cs`: `OcrEngine.TryCreateFromUserProfileLanguages`, with tiles for tall images | `IImageAnalyzer` | `ImageAnalyzerTests`: keep the text-joining rules, skip the Vision-only ones |
| `Image/ImageNormalizer.swift` | `Platform/WicImageNormalizer.cs`: WIC decode, fix DIB alpha, PNG encode, pixel hash over BGRA32 | `IImageNormalizer` | `ImageNormalizerTests` → `WicImageNormalizerTests`; the hash only has to match within one client |
| `Inputs/CaptureContext.swift` | `Platform/ContextReader.cs`: `GetForegroundWindow`, `GetWindowText`, process → product name; UI Automation for the browser address: Chromium's omnibox (`OmniboxViewViews`) or Firefox's `urlbar-input`, timeout 1 s (tuned: a cold Chrome tree is slow), one read at a time | `IContextReader` | `CaptureContextTests` |
| `Auth/TokenStore.swift` | `Platform/CredentialTokenStore.cs`: `CredWrite`/`CredRead`, target `com.meezer.capturesampleimages` | `ITokenStore` | `TokenStoreTests` |
| `Capture/HUD.swift` | `UI/Hud.xaml`: `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`, fades out | — | |
| `Capture/MenuView.swift`, `LatestCard.swift`, `CaptureRow.swift`, `Components.swift` | `UI/Flyout.xaml` + view models | — | DESIGN.md |
| `Capture/SettingsView.swift`, `ShortcutRecorder.swift` | `UI/SettingsWindow.xaml` | — | DESIGN.md |
| `Capture/AppModel.swift` | `Model/AppModel.cs` (CommunityToolkit.Mvvm), built from `AppServices`, over `AccountSession`, `RealtimeRunner` and `SnipCoordinator` | — | |
| `Capture/StatusItemDropTarget.swift` | Flyout `AllowDrop` + `DataObject` reading (Phase 6) | — | The tray icon can't take drops |
| Launch at login (`SMAppService` in `AppModel`) | `Platform/LoginItem.cs`: HKCU `Run`, read `StartupApproved\Run` back | `ILoginItem` | |
| `os.Logger` with `.private` | `Log.cs` in Core: `Log.Info("upload done {Id}", id)`; values are redacted unless wrapped in `Log.Public(x)` | — | `check.ps1` greps for Token, OcrText, WindowTitle and Url passed to `Log.*` |

## Test count to aim for

The Mac has 215 tests (Dec 2026). Phase 1 should port about 120 of them (API, multipart, store, queue, link policy, AI paste, filter, settings, engine) before any UI is built. Run `windows\bin\check.ps1` after every task.
