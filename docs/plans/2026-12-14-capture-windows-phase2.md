# Capture for Windows, Phase 2 (context and OCR) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Captures carry the browser page address and the image's text, and the excluded-apps list can be edited.

**Architecture:**
- The pure rules go in Capture.Core: which processes are browsers, which addresses count, and how a tall image is split for OCR.
- The Windows calls go in Capture.App\Platform, behind the existing seams. UI Automation reads the address and `Windows.Media.Ocr` reads the text.
- The engine starts reading the context before it normalises, using the window handle taken at copy time. Context and OCR never run on the UI thread.

**Tech Stack:** .NET 10, WPF, managed UI Automation (`System.Windows.Automation`), WinRT `Windows.Media.Ocr` and `Windows.Graphics.Imaging` through the 10.0.19041 TFM, and xUnit v3.

**Spec:** `windows/docs/SPEC.md` (items 7 and 8, and the Phase 2 row), with `windows/docs/BEHAVIOR.md` §3.1, §5, §6 and §10.1, and `windows/docs/PORTING.md`.

## Global Constraints

- **Logging:** never log OCR text, window titles or addresses. `check.ps1` enforces it.
- **Context:**
  - `meta.url` is http(s) only.
  - The address is best effort, with a timeout and an off switch. The settings key is `browserAddresses` (bool, default true). It's Windows-only, so the Mac has no such key.
- **OCR:**
  - Text lines are joined with `\n`. A failure gives `""`, and tags are always `[]` (decision 3).
  - Only installed languages are used. A very tall image is split into tiles.
- **Excluded apps:**
  - When the list is empty, the hint reads "No apps. Password managers are always skipped." (BEHAVIOR §3.1).
  - Each remove button has the tooltip "Remove {name}". The add button reads "Add app…".
- **UI thread:** nothing here runs on the UI thread. UI Automation is never called from the UI thread, because it can deadlock against our own windows.

## Review Focus

1. **A browser that hangs, or a huge accessibility tree.** The capture must still finish, with no address, within the timeout. Covered by `StuckRunnerStillTimesOut` and `OneReadAtATime`.
2. **The foreground changes between the copy and the read.** The address comes from the window that was in front at copy time. Covered by the `FrontApp.Window` handle, the engine test `ContextReadStartsBeforeNormalizing`, and the live Edge check.
3. **Chrome and Edge leave the scheme out of the address bar** ("example.com/page"), so it's read as https. Text that isn't an address is dropped (`SchemeLessAddressGetsHttps`, `NonURLOutputDropped`).
4. **No OCR language installed.** The analyzer returns `""` instead of throwing, and Settings tells the user how to add one (`NoLanguageGivesEmptyText`, `LanguagesHintWhenNoneInstalled`).
5. **A very tall screenshot** (for example 1200×30000) is read tile by tile, not refused (`TallImageIsSplitIntoTiles`, `ReadsTextBelowTheFirstTile`).

---

### Task 1: Browser address through UI Automation

**Files:**
- Modify: `windows/src/Capture.Core/Inputs/Context.cs`. FrontApp gains `nint Window = 0`.
- Create: `windows/src/Capture.Core/Inputs/BrowserAddress.cs`.
- Modify: `windows/src/Capture.App/Platform/ContextReader.cs`.
- Create: `windows/src/Capture.App/Platform/UiaAddressBar.cs`.
- Modify: `windows/src/Capture.Core/Settings/AppSettings.cs`. Add `BrowserAddresses`, key `browserAddresses`.
- Modify: `windows/src/Capture.Core/CaptureEngine.cs`. Start `context.ReadAsync` before Normalize, and cancel it on an early return.
- Modify: `windows/src/Capture.App/App.xaml.cs`, to wire the reader.
- Test: `tests/Capture.App.Tests/CaptureContextTests.cs`, `tests/Capture.Core.Tests/AppSettingsTests.cs`, `tests/Capture.Core.Tests/CaptureEngineTests.cs`.

**Interfaces:**
- Produces:
  - `static class BrowserAddress { bool IsBrowser(string processName); string? WebUrl(string? text); }`
  - `interface IAddressBar { string? Read(nint window); }`, in App.Platform.
  - `ContextReader(IAddressBar addresses, Func<bool> enabled, TimeSpan timeout)`, plus the default `ContextReader()` with no address.
  - `AppSettings.BrowserAddresses`.

**Rules:**
- The browsers are msedge, chrome, brave, vivaldi, opera, firefox and arc, matched case-insensitively.
- `WebUrl`:
  - trims the text;
  - takes an address with no scheme as https when it has no spaces and its host contains a dot;
  - keeps only http(s) addresses that have a host.
- Only one read runs at a time. While a read is still running, the next one gets null at once, so a hung browser can't pile up threads.
- The timeout is 1 s (Mac: 2 s; PORTING's 300 ms is too short for a cold Chrome accessibility tree).

- [ ] Port the six skipped tests:
  - `UnknownBrowserNil`: IsBrowser("notepad") is false, and the msedge, chrome and firefox family is true.
  - `UrlOnlyForBrowsers`: no call to the address bar for "WindowsTerminal".
  - `BrowserURLRecorded`: "https://example.com/page\n" becomes "https://example.com/page".
  - `RunnerTimeoutGivesNil`: the fake bar blocks for 5 s, the result is null, and it takes under 2 s with a 100 ms timeout.
  - `StuckRunnerStillTimesOut`: the fake bar ignores cancellation, and the result is the same.
  - `NonURLOutputDropped`: "", "missing value", "file:///etc/passwd", "javascript:alert(1)" and "search words" all give null.
- [ ] Add these tests:
  - `SchemeLessAddressGetsHttps`: "example.com/page" becomes "https://example.com/page".
  - `OffSwitchSkipsAddress`
  - `OneReadAtATime`
  - `UiaReadsNothingFromAWindowlessHandle`: `new UiaAddressBar().Read(0)` is null and doesn't throw.
  - `BrowserAddressesDefaultsOnAndRoundTrips`
  - `ContextReadStartsBeforeNormalizing`: the fake context records whether the fake normaliser had run.
- [ ] Run `windows\bin\check.ps1 -Filter CaptureContext`. Expected: the new tests fail.
- [ ] Implement. Then run `windows\bin\check.ps1`. Expected: all green.
- [ ] Live check: open Edge on a page, read its address from its hwnd with UiaAddressBar, and confirm the URL comes back.
- [ ] Commit "Windows: browser addresses through UI Automation".

### Task 2: OCR through Windows.Media.Ocr

**Files:**
- Create: `windows/src/Capture.Core/Image/OcrTiles.cs`.
- Create: `windows/src/Capture.App/Platform/WindowsOcr.cs`.
- Modify: `App.xaml.cs`, to use WindowsOcr in place of NoAnalysis.
- Test: `tests/Capture.Core.Tests/OcrTilesTests.cs` and `tests/Capture.App.Tests/ImageAnalyzerTests.cs`. Un-skip `DecodesForAnalysis` in ImageNormalizerTests.

**Interfaces:**
- Produces:
  - `static class OcrTiles { IReadOnlyList<OcrTile> Plan(int width, int height, int maxDimension); }`, with `record OcrTile(int Top, int Height, double Scale)`.
  - `WindowsOcr : IImageAnalyzer`, with `static IReadOnlyList<string> InstalledLanguages()`.

**Rules:**
- When the width is over the maximum, the whole image is scaled to fit that width, and the scaled height is tiled.
- Tiles are at most `max` high and overlap by 100 px (scaled), so a line cut at one tile edge is read whole in the next tile. A line read twice in the overlap is dropped when it equals the last line of the tile before.
- `OcrEngine.TryCreateFromUserProfileLanguages()` returns null when no language is installed, and the analyzer then returns `ImageAnalysis.Empty`.

- [ ] Write the tests:
  - `SmallImageIsOneTile`
  - `TallImageIsSplitIntoTiles`: 1200×30000 with a maximum of 10000 gives 4 tiles; together they cover 0..30000, and each one is ≤ 10000.
  - `WideImageIsScaledDown`
  - `OcrReadsRenderedText`: WPF renders "Error 502 Bad Gateway", and the result contains "502".
  - `BlankImageGivesEmptyText`
  - `ReadsTextBelowTheFirstTile`: text at y=12000 of a 800×13000 image.
  - `NotAnImageGivesEmptyText`
  - `DecodesForAnalysis`: a JPEG from Normalize reads.
  - `TagsAreAlwaysEmpty`
- [ ] Run them. Expected: they fail.
- [ ] Implement, run `check.ps1`, and commit "Windows: OCR through Windows.Media.Ocr".

### Task 3: Settings for excluded apps, browser addresses, OCR languages and the device name

**Files:**
- Modify: `SettingsViewModel.cs` and `UI/SettingsWindow.xaml`.
- Create: `windows/src/Capture.App/Platform/AppNames.cs`. It turns a process name into a display name, through a running process, then the registry's App Paths, and otherwise "{name}.exe".
- Modify: `AppSettings.cs`. Add `DeviceName` (key `deviceName`, Windows-only, null by default).
- Test: `tests/Capture.App.Tests/SettingsViewModelTests.cs` and `AppSettingsTests.cs`.

**Interfaces:**
- Produces:
  - `SettingsViewModel(AppModel, ILoginItem, string dataFolder, Action<string> openFolder, string? home = null, Func<string?>? pickApp = null, Func<string,string>? appName = null, IReadOnlyList<string>? ocrLanguages = null)`.
  - `ExcludedApps: ObservableCollection<ExcludedApp(string Process, string Name)>`.
  - `AddAppCommand` and `RemoveAppCommand(ExcludedApp)`.
  - `BrowserAddresses` (bool).
  - `OcrLanguagesText`.
  - `ExcludedHint`, which depends on whether the list is empty.

**Rules:**
- "Add app…" opens a file picker for .exe files and stores the file name without ".exe". A name already in the list isn't added again.
- The device name is saved on a successful sign-in, and shown as the field's default after that.
- The OCR line reads "Text recognition: English (United States), …". When no language is installed: "No text-recognition languages are installed. Add one in Windows Settings → Time & language → Language & region."
- The browser toggle reads "Read page addresses from browsers", with the hint "Edge, Chrome, Firefox, Brave, Vivaldi, Opera and Arc. Turn off to send only the app and window title."

- [ ] Write the tests:
  - `RemovingAnAppSavesTheList`
  - `AddingAnAppSavesItOnce`
  - `EmptyListShowsTheAlwaysSkippedHint`
  - `BrowserAddressesToggleSaves`
  - `LanguagesListed`
  - `LanguagesHintWhenNoneInstalled`
  - `DeviceNameKeptAfterSignIn`
- [ ] Run them. Expected: they fail.
- [ ] Implement, including the XAML.
- [ ] Run `check.ps1`. Then do a live check with `--open-settings` and a scratch data folder: driving UI Automation, remove an app and add it back.
- [ ] Commit "Windows: edit excluded apps; browser-address and OCR settings".

### Task 4: Review pass

- [ ] Run the architecture-review, design-consistency and code-organization-naming agents in parallel, REPORT ONLY. Check each finding against the code, then fix them in one pass, test first.
- [ ] Update `windows/CLAUDE.md` Status and the tracker artifact.
- [ ] Pull with rebase, then push.
