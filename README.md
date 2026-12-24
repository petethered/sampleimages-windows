# SampleImages for Windows

<img src="docs/images/icon.png" alt="SampleImages icon" width="96" align="right">

Every screenshot becomes a link you can paste anywhere, including into an AI coding session running over SSH, where you can't paste an image.

[![windows](https://github.com/petethered/sampleimages-windows/actions/workflows/windows.yml/badge.svg)](https://github.com/petethered/sampleimages-windows/actions/workflows/windows.yml)

**Download:** [sampleimages.com/download](https://sampleimages.com/download) (Windows 10 and 11, x64 and ARM64; signed, updates itself).
The Mac version lives in [sampleimages-mac](https://github.com/petethered/sampleimages-mac).

## What it does

- **A tray app that captures in the background:** screenshots (Win+PrtScn, the Screenshots folder), images you copy, and images shared to it from Snipping Tool or Explorer, or dropped on its window.
- **Copies a link, not a file.** Ctrl+Shift+4 opens Snipping Tool and puts the new screenshot's link on the clipboard. "Copy for AI paste" adds the app, the window title, the page address and the text in the image.
- **Reads the text in every capture** on the PC (Windows OCR), so captures are searchable.
- **Stays in sync** with your other devices within a couple of seconds, and follows the Windows light, dark and contrast themes.

## How this was built

I built SampleImages with [Claude Code](https://claude.com/claude-code) agents doing most of the typing, and me deciding what gets built and checking that it's right. The Windows app was a port of the Mac app done by an agent on a Windows PC, working from written documents rather than from the Mac code alone:

- [docs/BEHAVIOR.md](docs/BEHAVIOR.md): what the Mac app does, written as the spec the Windows app matches.
- [docs/API.md](docs/API.md) and [docs/DESIGN.md](docs/DESIGN.md): the API as a desktop client uses it, and the look.
- [docs/plans/](docs/plans/): the phase-by-phase plans, each task with the tests that prove it.
- [docs/API-CHANGES.md](docs/API-CHANGES.md): how the Windows agent asked the Mac session for server changes, and how each was marked live.
- [CLAUDE.md](CLAUDE.md): what the agent reads before touching the code. It's written for the private repo this one is exported from, so `windows/` there means this repo's root, and `credentials\` is a private folder that isn't here.

Every change starts with a test that fails, and the work ends with one review by independent agents that only report, never edit ([.claude/agents/](.claude/agents/)). Each finding is checked against the code before one fix pass. For an example, see the commits [Windows: tests for review findings (expected to fail)](https://github.com/petethered/sampleimages-windows/commit/3b82042) and [Windows: fixes from the full review](https://github.com/petethered/sampleimages-windows/commit/108fce6): eleven tests failed on CI first, including the one that showed why an older test was flaky, and then passed.

The history is the real one, with private details (accounts, server names) replaced.

## Build and test

Requires the .NET 10 SDK on Windows.

```powershell
bin\check.ps1     # build (warnings are errors), unit tests, privacy check on log calls
```

The solution has `Capture.Core` (the testable logic: capture pipeline, upload queue, API client, realtime, settings), `Capture.App` (the WPF tray app and its Windows adapters), `Capture.Share` (the Share target), `Capture.Shared` (the code those two exes both run), their tests and `Capture.TestSupport` (the fakes the tests share). "Capture" was the product's name before it became SampleImages; code names, the package ID and storage folders kept it so installed copies keep their settings and sign-in.

## Licence

Copyright © 2026 Peter Azuolas. All rights reserved. The code is published to be read, not reused; see [LICENSE](LICENSE).
