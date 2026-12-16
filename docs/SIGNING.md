# Signing Windows builds

Capture for Windows is signed with **Azure Artifact Signing** (formerly Trusted Signing). Pete set up the MEEZER LLC account on 2026-12-14, so decision 5 in `windows/CLAUDE.md` is settled.

| What | Value |
|---|---|
| Endpoint (region East US) | `https://eus.codesigning.azure.net/` |
| Signing account | `meezer-signing` |
| Certificate profile | `meezer-public-cert` (public trust) |
| Publisher shown by Windows | MEEZER LLC |
| Timestamp server | `http://timestamp.acs.microsoft.com` |

`windows/signing/metadata.json` holds the first three. They are names, not secrets, so the file is committed. Access comes from your Azure sign-in (`az login`) on a machine, or from a service principal in CI.

## One-time setup on a Windows machine

1. **Windows SDK build tools** 10.0.22621.755 or newer, for the 64-bit `signtool.exe`:
   `winget install -e --id Microsoft.WindowsSDK.10.0.26100` (any SDK ≥ 22621.755; **verify the id** with `winget search WindowsSDK`).
2. **.NET 8 runtime.** The signing client needs it, alongside the .NET 10 SDK used to build:
   `winget install -e --id Microsoft.DotNet.Runtime.8`.
3. **Artifact Signing client tools.** These provide `Azure.CodeSigning.Dlib.dll`:
   `winget install -e --id Microsoft.Azure.ArtifactSigningClientTools`.
4. **Azure CLI:** `winget install -e --id Microsoft.AzureCLI`. Then Pete runs `az login` with the account that holds the signer role on `meezer-signing`. That sign-in is his to do.

`windows\bin\setup.ps1` checks the signing tools too: they show as warnings until Phase 5, since earlier phases don't need them.

## Signing by hand

```powershell
windows\bin\sign.ps1 path\to\Capture.exe [more files...]
```

It finds the 64-bit `signtool.exe` and the x64 `Azure.CodeSigning.Dlib.dll` (by its PE type: the current client tools put it at the top of `%LOCALAPPDATA%\Microsoft\MicrosoftArtifactSigningClientTools\`, not under `x64\`), then runs:

```powershell
signtool.exe sign /v /debug /fd SHA256 /tr "http://timestamp.acs.microsoft.com" /td SHA256 `
  /dlib "<...>\Azure.CodeSigning.Dlib.dll" /dmdf "windows\signing\metadata.json" <file>
```

It then checks each file with `signtool verify /pa /v`, and that the signing certificate's name is MEEZER LLC (`Get-Signer`; signtool's "Issued to" lines start at Microsoft's root). The certificates are short-lived and rotate, but the subject stays `CN=MEEZER LLC, O=MEEZER LLC, L=Las Vegas, S=Nevada, C=US`, which the share package's Publisher must match.

**Success looks like this:**
- signtool prints `Successfully signed`;
- in Explorer, right-click the file → Properties → Digital Signatures shows **MEEZER LLC** with a timestamp.

## What gets signed (Phase 5)

`bin\release.ps1` does all of it (windows/CLAUDE.md, Releasing):
- `Capture.exe`, `Capture.dll`, `Capture.Core.dll`, the share target `Capture.Share.exe` and `Capture.Share.dll`, and the share package `Capture.Share.msix` are signed with `sign.ps1` before `vpk pack`.
- `Setup.exe`, `Update.exe` and Velopack's own DLLs are signed by `vpk pack --signParams`, with the same signtool arguments. vpk 1.2.161 also has `--azureTrustedSignFile`, which isn't used.
- Every file of ours and both installers are verified before the hand-off.

The first signed build was 1.0.0, on 2026-12-15.

## In CI (GitHub Actions)

Use Microsoft's signing action. Its name has changed with the product rename, so **verify the current name and version**. Give it:
- the endpoint, account and profile from the table above;
- a service principal's `AZURE_TENANT_ID`, `AZURE_CLIENT_ID` and `AZURE_CLIENT_SECRET` as repo secrets.

**Pete's part:** he creates the service principal (an Entra app registration), gives it the **Artifact Signing Certificate Profile Signer** role on `meezer-signing`, and adds the three secrets. Never put them in the repo, a log or `credentials\`. Until he has, sign releases by hand on the Windows machine with `sign.ps1`.

## SmartScreen

A valid MEEZER LLC signature removes "Unknown publisher". SmartScreen may still warn on early downloads until the certificate builds reputation, which is normal for new signers. Don't try to work around it.
