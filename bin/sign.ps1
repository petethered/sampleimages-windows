#Requires -Version 7
<#
.SYNOPSIS
  Signs files with MEEZER LLC's Azure Artifact Signing certificate, then verifies them.
  Verbose; ends with a SUMMARY block. Needs the tools in windows\docs\SIGNING.md and an `az login`.
.EXAMPLE
  windows\bin\sign.ps1 windows\artifacts\publish\Capture.exe
#>
param([Parameter(Mandatory, ValueFromRemainingArguments)][string[]]$Files)
$ErrorActionPreference = 'Continue'
. "$PSScriptRoot\lib.ps1"
$metadata = Join-Path (Get-RepoRoot) 'windows\signing\metadata.json'
$failed = 0

Write-Banner 'Capture sign'

# --- Tools ------------------------------------------------------------------------
Write-Step 'finding the 64-bit signtool.exe'
$kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
$signtool = Get-ChildItem $kits -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $signtool) { Write-Fail "no x64 signtool.exe under $kits (install the Windows SDK, see SIGNING.md)"; Write-Summary 'FAIL'; exit 1 }
Write-Ok $signtool.FullName

Write-Step 'finding the x64 Azure.CodeSigning.Dlib.dll'
$roots = @("$env:LOCALAPPDATA\Microsoft\MicrosoftArtifactSigningClientTools", "$env:LOCALAPPDATA\Microsoft\MicrosoftTrustedSigningClientTools",
           "${env:ProgramFiles}\Microsoft\ArtifactSigningClientTools", "${env:ProgramFiles(x86)}\Microsoft\ArtifactSigningClientTools")
$dlib = $roots | Where-Object { Test-Path $_ } | ForEach-Object { Get-ChildItem $_ -Recurse -Filter Azure.CodeSigning.Dlib.dll -ErrorAction SilentlyContinue } |
    Where-Object { $_.FullName -match '\\x64\\' } | Select-Object -First 1
if (-not $dlib) { Write-Fail 'no x64 Azure.CodeSigning.Dlib.dll found (winget install -e --id Microsoft.Azure.ArtifactSigningClientTools; verify its install folder)'; Write-Summary 'FAIL'; exit 1 }
Write-Ok $dlib.FullName

Write-Step 'checking the Azure sign-in'
az account show *> $null
if ($LASTEXITCODE -ne 0) { Write-Fail 'not signed in to Azure: Pete runs  az login'; Write-Summary 'FAIL'; exit 1 }
Write-Ok 'signed in to Azure'

# --- Sign and verify each file ------------------------------------------------------
foreach ($file in $Files) {
    $path = Resolve-Path $file -ErrorAction SilentlyContinue
    if (-not $path) { Write-Fail "no such file: $file"; $failed++; continue }
    Write-Step "signing $file"
    $log = & $signtool.FullName sign /v /debug /fd SHA256 /tr 'http://timestamp.acs.microsoft.com' /td SHA256 `
        /dlib $dlib.FullName /dmdf $metadata $path 2>&1
    if ($LASTEXITCODE -ne 0 -or -not ($log -match 'Successfully signed')) {
        $log | Select-Object -Last 15 | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
        Write-Fail "signing $file failed"; $failed++; continue
    }
    $verify = & $signtool.FullName verify /pa /v $path 2>&1
    $signer = ($verify | Select-String 'Issued to: (.+)' | Select-Object -First 1).Matches.Groups[1].Value
    if ($LASTEXITCODE -eq 0) { Write-Ok "$file signed and verified (issued to: $signer)"; Add-Note "signed: $file ($signer)" }
    else { Write-Fail "$file signed but didn't verify"; $failed++ }
}

if ($failed -eq 0) { Write-Summary 'OK' } else { Write-Summary 'FAIL' }
exit $failed
