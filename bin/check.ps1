#Requires -Version 7
<#
.SYNOPSIS
  Builds Capture for Windows (Release), runs every test, and checks that no log call passes
  a token, OCR text, a window title or an address. Verbose; ends with a SUMMARY block.
.PARAMETER Filter
  Run only tests whose fully-qualified name contains this text (dotnet test --filter).
.EXAMPLE
  windows\bin\check.ps1
  windows\bin\check.ps1 -Filter Multipart
#>
param([string]$Filter)
$ErrorActionPreference = 'Continue'
. "$PSScriptRoot\lib.ps1"
$win = Join-Path (Get-RepoRoot) 'windows'
$sln = Get-ChildItem $win -Filter 'Capture.sln*' -File | Select-Object -First 1
$failed = 0

Write-Banner 'Capture check'

if (-not $sln) {
    Write-Warn 'no solution yet (windows\Capture.slnx): Phase 0 creates it'
    Write-Summary 'OK (nothing to build yet)'
    exit 0
}
$out = Join-Path $win 'artifacts\check'
New-Item -ItemType Directory -Force $out | Out-Null

# --- Build ------------------------------------------------------------------------
Write-Step "dotnet build $($sln.Name) -c Release"
$sw = [Diagnostics.Stopwatch]::StartNew()
dotnet build $sln.FullName -c Release -nologo -v:quiet *> (Join-Path $out 'build.log')
if ($LASTEXITCODE -ne 0) {
    Select-String -Path (Join-Path $out 'build.log') -Pattern 'error' | Select-Object -First 20 | ForEach-Object { Write-Host "  $($_.Line)" -ForegroundColor Red }
    Write-Fail "build failed, see windows\artifacts\check\build.log"
    Write-Summary 'FAIL'; exit 1
}
Write-Ok "built in $([int]$sw.Elapsed.TotalSeconds)s"; Add-Note 'build: ok (warnings are errors)'

# --- Tests ----------------------------------------------------------------------------
# Microsoft.Testing.Platform runner (opted in by windows\global.json, so run from windows\).
$testArgs = @('test', '--solution', $sln.FullName, '-c', 'Release', '--no-build', '--no-progress',
    '--results-directory', $out, '--report-xunit-junit')
if ($Filter) {
    # A project with no matching test exits 8 (zero tests ran); that's normal when filtering.
    $testArgs += @('--filter', "FullyQualifiedName~$Filter", '--ignore-exit-code', '8')
    Write-Step "dotnet test (filter: $Filter)"
} else { Write-Step 'dotnet test (all projects)' }
$testLog = Join-Path $out 'test.log'
Push-Location $win
dotnet @testArgs *> $testLog
$code = $LASTEXITCODE
Pop-Location
# CI runners keep the test output in colour: strip the escape codes before reading the totals.
$plain = (Get-Content $testLog) -replace "`e\[[0-9;]*m", ''
$count = @{}
foreach ($k in 'total', 'succeeded', 'failed', 'skipped') {
    $m = $plain | Select-String -Pattern "^\s+${k}: (\d+)" | Select-Object -Last 1
    $count[$k] = if ($m) { [int]$m.Matches[0].Groups[1].Value } else { 0 }
}
$line = "$($count.succeeded) passed, $($count.failed) failed, $($count.skipped) skipped (of $($count.total))"
if ($code -ne 0 -or $count.failed -gt 0) { Write-Fail "tests: $line" } else { Write-Ok "tests: $line" }
Add-Note "tests: $line"
if ($code -ne 0) {
    $plain | Select-String -Pattern '^\s*failed \S' | Select-Object -First 20 | ForEach-Object { Write-Host "  $($_.Line.Trim())" -ForegroundColor Red }
    Write-Fail 'tests failed, see windows\artifacts\check\test.log'; $failed++
}
# A run that finds no tests proves nothing: fail it, unless a filter matched nothing on purpose.
if ($count.total -eq 0 -and -not $Filter) { Write-Fail 'no tests ran'; $failed++ }
elseif ($count.total -eq 0) { Write-Warn "no tests match '$Filter'" }

# --- Privacy: log calls must not carry user data -----------------------------------
Write-Step 'privacy check: Log.* calls with tokens, OCR text, window titles or addresses'
$pattern = 'Log\.\w+\([^;]*\b(Token|DeviceToken|OcrText|Text\s*=|WindowTitle|Title|Url|Address)\b'
$hits = Get-ChildItem (Join-Path $win 'src') -Recurse -Filter *.cs |
    Select-String -Pattern $pattern |
    Where-Object { $_.Line -notmatch 'privacy-check: allow' }
if ($hits) {
    foreach ($h in $hits) { Write-Fail "$($h.Path | Resolve-Path -Relative):$($h.LineNumber): $($h.Line.Trim())" }
    Write-Fail "$(@($hits).Count) log call(s) may leak user data (mark a reviewed false positive with  // privacy-check: allow)"; $failed++
} else { Write-Ok 'no log call passes user data'; Add-Note 'privacy check: ok' }

# --- The release script's helpers ------------------------------------------------------
Write-Step 'release-lib tests'
$releaseLog = Join-Path $out 'release-lib.log'
pwsh -NoProfile -File (Join-Path $PSScriptRoot 'test-release.ps1') *> $releaseLog
$releaseLine = (Get-Content $releaseLog | Select-String '^release-lib tests:' | Select-Object -Last 1).Line
if ($LASTEXITCODE -eq 0) { Write-Ok $releaseLine; Add-Note $releaseLine }
else { Write-Fail "$releaseLine, see windows\artifacts\check\release-lib.log"; $failed++ }

if ($failed -eq 0) { Write-Summary 'OK' } else { Write-Summary 'FAIL' }
exit $failed
