# Capture for Windows

Not built yet. This folder is the handoff for an agent working on a Windows PC: the spec, the API and behaviour references, the porting map, the design and the machine setup.

Start here:
1. Set up the machine: `docs/SETUP.md`, then `bin\setup.ps1`.
2. Point Claude Code at `windows/CLAUDE.md`.

| File | What it is |
|---|---|
| `CLAUDE.md` | Agent instructions: stack, layout, rules, open decisions, Windows facts |
| `docs/SPEC.md` | What v1 does and doesn't do, plus the phases |
| `docs/BEHAVIOR.md` | What the Mac app does, as the spec the Windows app matches |
| `docs/API.md` | The API as a desktop client uses it |
| `docs/PORTING.md` | Mac files and tests → Windows projects and tests |
| `docs/DESIGN.md` | Flyout and settings design: tokens, layout, copy |
| `docs/SETUP.md` | Tools, repo, credentials, first prompt |
| `docs/SIGNING.md` | Azure Artifact Signing: account, tools, `bin/sign.ps1`, CI |
| `bin/setup.ps1` | Checks the machine (`-Install` to winget the missing tools) |
| `bin/check.ps1` | Build + tests + privacy log check |
| `bin/sign.ps1` | Sign files with MEEZER LLC's certificate and verify |
| `signing/metadata.json` | The signing account's endpoint, account and profile names |
| `ci/windows.yml` | GitHub Actions template (x64 + ARM64) |

Background: the feasibility report, https://claude.ai/artifact/C6dGSUiqbY8XnYHpaAyAtF.
