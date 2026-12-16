# Design: flyout and settings

The Mac app's design is direction C, "Latest first" (menu), and S3, "Refined tabs" (settings), both picked by Pete on 2026-12-14. The canvas is https://claude.ai/artifact/5QwXU5Uhob5Bh4B2FHgqMw. The Windows app keeps the same layout, tokens and copy, rendered with Windows 11 materials (Mica/acrylic flyout background, Segoe UI Variable) rather than imitating macOS.

Source of truth for the values: `mac/Sources/Capture/DesignTokens.swift`. The layout is in `MenuView.swift`, `LatestCard.swift`, `CaptureRow.swift` and `SettingsView.swift`. The web app's look (`WEB_DESIGN.md`) uses the same accent.

## Tokens

Put these in `UI/Tokens.xaml` as resources, and use them, not literals. Colours (the accent too) live in `UI/Colors.Light.xaml` and `UI/Colors.Dark.xaml`, and windows always use them as `DynamicResource`, so a theme change restyles open windows.

| Token | Value | Use |
|---|---|---|
| Accent | `#D9542B` | the only accent: the primary button (Copy for AI paste), the focus ring, the account initial |
| AccentWash | accent at 12% | hover/selected wash |
| Ok | light `#2F7A4B` / dark `#5FBF83` | uploaded |
| Busy | light `#9A6A12` / dark `#E0B356` | uploading / queued |
| Problem | light `#B2401C` / dark `#F08A63` | failed |
| Control | text colour at 6% | icon-button background |
| ControlHover | text colour at 11% | |
| Hairline | text colour at 10% | separators |
| Spacing | 2, 4, 6, 8, 10, 12, 14 | 4-pt steps |
| Radius | 5 small, 7 control, 9 card | Win11 uses 4/8, so 5/7/9 is fine |
| Flyout width | 380 | |
| Hero (latest image) height | 196 | |
| Row | height 48, thumbnail 52×36 | |
| List max height | 300 | then it scrolls |
| Icon button | 26×26 | |
| Settings | width 500, label column 132, tab 70×50, pane height 340 (fixed so tabs never resize the window), avatar 44 | |
| Type | title 13 semibold; body 12; body strong 12 semibold; meta 11; section 11 semibold; settings header 15 semibold; settings body 13 | Segoe UI Variable |

Follow Windows, and update live when it changes (`UI/Theme.cs`):

- **Light or dark** from `AppsUseLightTheme`. In dark mode, Settings and the welcome window get a dark title bar.
- **Contrast themes** (Aquatic, Desert, Dusk, Night sky, or the user's own): only the theme's colours, nothing of ours, the accent included (`Theme.ContrastColors`). Text is WindowText on Window; the accent and selections are Highlight with HighlightText; links and accent text are HotTrack; disabled text is GrayText. Shapes that rely on a fill in light and dark (icon buttons, chips, the notice, rows on hover) get a WindowText outline (`Edge`), and hover and selection outline in Highlight.
- **Every plain WPF control** (button, check box, text field, scroll bar, tooltip) has a themed style in `UI/Controls.xaml`. WPF's own look ignores dark mode and only half-follows a contrast theme. Keyboard focus shows a ring in `FocusRing`, only for keyboard use.
- To check a theme without changing Windows, start the app with `CAPTURE_THEME` set to `light`, `dark` or `contrast` (the contrast mapping with this PC's colours).

## Flyout layout (top to bottom)

1. **Header:** the title "SampleImages" on the left; on the right, a search box 180 wide with a magnifier and the placeholder "Search text in captures" (it searches OCR text).
2. **Banner** (when needed): one notice with an action button, for example "Sign in to upload: captures are queued." with "Sign in…". Take the exact strings from BEHAVIOR.md.
3. **Latest card:**
   - the newest capture large (196 high, rounded 9);
   - below it, the app, the time and the status ("Uploading…", "Uploaded", the failure reason over up to 3 lines with Retry);
   - then the actions: **Copy for AI paste** (accent, primary), then Link and Share link as quieter buttons.
   - A click on the image copies the image.
4. **"Earlier"** section label, then rows:
   - each row has a thumbnail, the app and time, and icon buttons for link / AI paste / more;
   - a row click copies the image.
5. **Empty state:** "Nothing captured yet. Take a screenshot or copy an image." While searching, it reads "No captures match."
6. **Footer:** links for "Open web app", "Pause capture" (it reads "Resume capture" while paused), "Settings…" and "Quit".

The flyout opens above the tray icon, positioned by the work area (the taskbar can be on any edge). It closes when it loses focus or on Escape. Keyboard: arrows move through the rows, Enter copies the AI paste, Ctrl+C copies the image.

## Settings (S3, "Refined tabs")

- **Tab bar** across the top, with an icon over each label, matching the Mac: **Account, Capture, Shortcut, General**. The last tab used is remembered.
- **Signature detail:** the account header, with the initial in an accent circle (44), the email, and a status dot (Signed in / Not verified / Signed out).
- **Rows:** right-aligned labels in the 132 column, then native controls.
- **Contents:** each tab holds what the Mac's tab holds (BEHAVIOR.md, Settings).
  - Capture: the master switch "Screenshots and copied images", the Screenshots folder (Auto / On / Off), ignored apps, browser addresses.
  - Shortcut: the recorder, and what Ctrl+Shift+4 copies (Link / Share link / AI paste).
  - General: "Open SampleImages at login"; Updates ("Check for updates automatically", "Check now…", and the hint "You're on SampleImages {version}."); where the data lives (`%LOCALAPPDATA%\Capture`, selectable). In a development build the update controls are off, and the hint adds "Updates work in the installed app."
- **Windows additions:**
  - General: installed OCR languages.
  - Capture: a hint to pin the tray icon.

## Icons

Use Segoe Fluent Icons (`Segoe Fluent Icons` font, with `Segoe MDL2 Assets` as the fallback on Windows 10). No emoji as icons. The app icon is the Mac's ("Viewfinder link", `mac/Resources/art/AppIcon.svg`), drawn by `UI/AppIconArt.cs` and rendered to `Assets/AppIcon.ico` for the exe, taskbar and windows (regenerate with `CAPTURE_WRITE_ICON=1`, see `AppIconArtTests`). The tray icon is the same art; while uploading, needing attention or paused it wears a small dark badge with that state's glyph, and paused also fades the art.
