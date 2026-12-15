# Capture for Windows, Phase 4 (hotkey) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ctrl+Shift+4 opens Snipping Tool. The snip becomes a hotkey capture whose link is copied once it uploads, as ⌃⇧4 does on the Mac. Settings gains a Shortcut tab with a recorder and the "It copies" choice.

**Architecture:**
- `RegisterHotKey` runs on the existing message-only window, behind `IGlobalHotkey`.
- On a press, `SnipSession` (Core, pure) is armed and `ms-screenclip:` is launched. The next clipboard image within 60 s is ingested with source Hotkey, which already drives the engine's auto-copy (BEHAVIOR §8.2, built in Phase 1).
- A taken shortcut shows a flyout notice, and in Settings it shows in red.

**Tech Stack:** .NET 10, WPF, Win32 `RegisterHotKey` / `WM_HOTKEY`, and xUnit v3.

**Spec:** `windows/docs/SPEC.md` item 9 and decision 4, `windows/docs/BEHAVIOR.md` §2.3, §8.2 and §10.1 (Shortcut), and `windows/docs/PORTING.md` (GlobalHotkey, SnipLauncher).

## Global Constraints

- **Combo rules:**
  - the default is Ctrl+Shift+4;
  - a combo needs Ctrl, Alt or Win;
  - it's stored as `hotkey` in settings.json, and an empty value means off;
  - it displays as "Ctrl+Shift+4".
- **Taken shortcut:**
  - the copy is "{combo} is taken by another app. Choose another shortcut in Settings.", with the button "Settings…" in the flyout;
  - in the recorder, the same text shows in red and the old shortcut is kept.
- **Recorder:** while it listens, the hotkey is unregistered.
- **Pause:** the hotkey still works while capture is paused.
- **Shortcut tab hints:**
  - "Opens Snipping Tool, then copies once the upload finishes." This is the Mac's hint with Snipping Tool in place of the crosshair.
  - Link: "Private unless the capture is shared."
  - Share link: "Shares the capture, then copies its public link."
  - AI paste: "The link plus the text in the image, ready to paste to Claude."

## Review Focus

1. **The snip is cancelled (Esc).** Nothing is captured, and the session expires after 60 s, so a later ordinary copy is a normal clipboard capture (`ExpiredSessionClaimsNothing`).
2. **Capture is paused when the hotkey is pressed.** The snip is still captured (`HotkeyWorksWhilePaused`).
3. **The shortcut is taken at launch.** The flyout notice shows, and the rest of the app works (`TakenShortcutShowsNotice`).
4. **A recorder press with only modifiers** (Ctrl held alone) is ignored, not stored (`FromKeyEvent`).
5. **Snipping Tool can't open** (removed, or blocked by policy). The HUD says so, and the session isn't left armed (`LaunchFailureSaysSo`).

---

### Task 1: SnipSession and key events (Core)

**Files:**
- Create: `windows/src/Capture.Core/Hotkey/SnipSession.cs` and `windows/src/Capture.Core/Hotkey/IGlobalHotkey.cs`.
- Modify: `Hotkey/KeyCombo.cs`, adding `FromKeyEvent`.
- Test: `tests/Capture.Core.Tests/SnipSessionTests.cs`; un-skip `KeyComboTests.FromKeyEvent`.

**Interfaces:**
- Produces:
  - `SnipSession(TimeProvider)`, with `Arm()`, `bool TryClaim()`, `bool Armed`, `void Cancel()`, and `static TimeSpan Window = 60 s`.
  - `IGlobalHotkey`, with `event Action Pressed`, `bool Register(KeyCombo)` and `void Unregister()`.
  - `KeyCombo.FromKeyEvent(int vk, ModifierKeys)`.

- [ ] Tests:
  - `ArmedSessionClaimsOnce`
  - `ExpiredSessionClaimsNothing`
  - `CancelDisarms`
  - `FromKeyEvent`: modifier-only keys give null, and Ctrl+Shift+4 gives the default.
- [ ] Do the TDD cycle, then commit.

### Task 2: Wiring (App)

**Files:**
- Create: `Platform/GlobalHotkey.cs` (RegisterHotKey on HiddenWindow, MOD_NOREPEAT) and `Platform/SnipLauncher.cs` (`ms-screenclip:`, returns bool).
- Modify: `AppModel.cs`:
  - register at Start;
  - expose `HotkeyNotice`;
  - add `SetHotkey(KeyCombo?) → string?` (an error message), plus `SuspendHotkey()` and `ResumeHotkey()`;
  - on a press, arm the session and launch Snipping Tool; while armed, ingest the next copied image as Hotkey, even while paused.
- Modify: `FlyoutViewModel`, to show the notice with "Settings…".
- Modify: `App.xaml.cs`.
- Test: `AppModelHotkeyTests`:
  - `PressOpensSnippingToolAndNextCopyIsAHotkeyCapture`
  - `HotkeyWorksWhilePaused`
  - `TakenShortcutShowsNotice`
  - `LaunchFailureSaysSo`
  - `SetHotkeyKeepsOldWhenTaken`
  - `TurningOffUnregisters`
- [ ] Do the TDD cycle, then commit.

### Task 3: The Shortcut tab

**Files:**
- Modify: `SettingsViewModel.cs` and `UI/SettingsWindow.xaml`. The tab bar gets four tabs. Add a recorder control (a button that listens for a key press), a Turn off button, and the segmented "It copies" control with its hints.
- Test: `SettingsViewModelTests`:
  - `RecorderShowsCurrentShortcut`
  - `RecordingSetsShortcut`
  - `TakenShortcutShowsInRed`
  - `TurnOffStoresEmpty`
  - `ItCopiesSaves`
  - `ShortcutHintByValue`
- [ ] Do the TDD cycle. Then check it live by screenshot (tabs, and recording a combo through UI Automation and SendKeys).
- [ ] Run a live hotkey check: launch the app in a scratch folder, send Ctrl+Shift+4, and confirm Snipping Tool opens. Close it with Esc; this needs no account.
- [ ] Commit.

### Task 4: Review pass

- [ ] Run the reviewers, make one fix pass, update the docs and the tracker, then push.
