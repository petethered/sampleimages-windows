# Setting up a Windows machine for this work

Two choices:

- **Parallels** on Pete's Mac (Windows 11 ARM64). It's free of extra hardware, and it's how ARM64 gets tested.
- **A real x64 PC** (or a cloud VM). It's better for testing x64 and SmartScreen.

CI builds both architectures either way.

## 1. Install tools

From any PowerShell. Windows' built-in PowerShell 5.1 is fine for `setup.ps1 -Install`: it installs PowerShell 7, then runs itself again in it. Every other script needs PowerShell 7, so open `pwsh` from then on. The manual equivalent:

```powershell
winget install --id Microsoft.PowerShell -e          # PowerShell 7
winget install --id Git.Git -e
winget install --id GitHub.cli -e
winget install --id Microsoft.DotNet.SDK.10 -e        # .NET 10 SDK (verify the id: winget search DotNet.SDK)
winget install --id Anthropic.ClaudeCode -e           # or: npm i -g @anthropic-ai/claude-code  (verify)
```

For signing (Phase 5, see `SIGNING.md`): the Windows SDK (≥ 10.0.22621.755), the .NET 8 runtime, `Microsoft.Azure.ArtifactSigningClientTools` and `Microsoft.AzureCLI`.

Optional: Visual Studio 2026 Community, with the ".NET desktop development" workload, for the XAML designer and debugger. The `dotnet` CLI alone is enough to build, test and run.

## 2. Get the repo

The repo is private (`petethered/capture-sampleimages`).

```powershell
gh auth login          # Pete signs in; the agent can't do this step
gh repo clone petethered/capture-sampleimages
cd capture-sampleimages
git config core.autocrlf false   # keep LF endings, as the Mac side uses
```

## 3. Credentials (Pete copies these by hand)

Make `credentials\` at the repo root. It's gitignored. Copy into it from the Mac's `credentials/` folder:

| File | Needed for | Copy? |
|---|---|---|
| `capture-test-account.txt` | signing the app in as test@example.com | **yes** |
| `capture-account*.txt` | Pete's own accounts | **no**, never on the Windows machine |
| `id_rsa` | server access | **no**: API and server changes are made from the Mac session |
| `b2.txt`, `postmark.txt`, `ably.txt` | server-side only | **no** |

Signing needs no file here: it uses `az login` on this machine, or a service principal in GitHub Actions secrets (`SIGNING.md`).

## 4. Check

```powershell
windows\bin\setup.ps1     # everything green → paste the SUMMARY block to Claude
windows\bin\check.ps1     # before Phase 0 it says "no solution yet"; after, it builds and tests
```

## 5. Start the agent

In the repo root, start Claude Code and paste this:

> Read windows/CLAUDE.md and the docs it lists. Then confirm the open decisions with me, and write the Phase 0–1 plan for my review. Don't build anything until I approve the plan.

## Testing notes

- In Parallels, give Windows at least 4 GB and turn off "Share Mac clipboard" while testing the clipboard listener. Otherwise Mac clipboard changes arrive too, which is confusing, though they're a good extra test later.
- Win+Shift+S opens Snipping Tool; Win+PrtScn saves to the Screenshots folder.
- Sign the test device out (Settings → Account) when you're done, and delete the test captures in the web app.
