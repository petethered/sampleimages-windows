#Requires -Version 7.3
<#
.SYNOPSIS
  Builds a signed Capture for Windows release (x64 and ARM64), checks every signature, writes
  latest-windows.json, and hands the release to the Mac session as a GitHub release (windows-v<version>).
  Verbose; ends with a SUMMARY block. See "Releasing" in windows/CLAUDE.md.
.PARAMETER Notes
  What changed, in plain words (the GitHub release notes). Required unless -DryRun.
.PARAMETER FirstRelease
  Allow a missing live latest-windows.json (only the very first release).
.PARAMETER NoHandOff
  Build, sign and verify, but don't create the GitHub release.
.PARAMETER DryRun
  Unsigned packaging check: skips signing, the Azure sign-in, the clean-tree and version gates and the
  hand-off. For testing the build only: its output must never be published.
.EXAMPLE
  windows\bin\release.ps1 -Notes "Share target and updates" -NoHandOff
#>
param([string]$Notes = '', [switch]$FirstRelease, [switch]$NoHandOff, [switch]$DryRun)
$ErrorActionPreference = 'Continue'
. "$PSScriptRoot\lib.ps1"
. "$PSScriptRoot\release-lib.ps1"
$repo = Get-RepoRoot
$win = Join-Path $repo 'windows'
$packId = 'com.meezer.capturesampleimages'
$site = $script:DownloadSite
$archs = 'x64', 'arm64'
if ($DryRun) { $NoHandOff = $true }

function Stop-Release([string]$Why) {
    Write-Fail $Why
    Write-Summary 'FAIL'
    exit 1
}

Write-Banner 'Capture release (Windows)'
if ($DryRun) { Write-Warn 'dry run: unsigned, nothing handed off; never publish this output' }
if (-not $DryRun -and $Notes.Trim().Length -eq 0) { Stop-Release 'pass -Notes "what changed"' }

# --- 1. Tools ----------------------------------------------------------------------
Write-Step 'finding the tools'
$kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
$sdkBin = Get-ChildItem $kits -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName 'x64' } | Where-Object { Test-Path (Join-Path $_ 'makeappx.exe') } | Select-Object -First 1
if (-not $sdkBin) { Stop-Release "no makeappx.exe under $kits (install the Windows SDK, see SIGNING.md)" }
$makeappx = Join-Path $sdkBin 'makeappx.exe'
$signtool = Join-Path $sdkBin 'signtool.exe'
$makepri = Join-Path $sdkBin 'makepri.exe'
if (-not (Test-Path $makepri)) { Stop-Release "no makepri.exe in $sdkBin (it comes with the Windows SDK)" }
Write-Ok "Windows SDK: $sdkBin"
Push-Location $win
dotnet tool restore *> $null
$vpkOk = $LASTEXITCODE -eq 0
Pop-Location
if (-not $vpkOk) { Stop-Release 'dotnet tool restore failed (vpk, in windows\dotnet-tools.json)' }
Write-Ok 'vpk restored'
$dlib = $null
if (-not $DryRun) {
    $dlib = Find-SigningDlib
    if (-not $dlib) { Stop-Release 'no x64 Azure.CodeSigning.Dlib.dll (winget install -e --id Microsoft.Azure.ArtifactSigningClientTools)' }
    Write-Ok "signing client: $($dlib.FullName)"
    if (-not (Get-Command az -ErrorAction SilentlyContinue)) { Stop-Release 'Azure CLI missing (winget install -e --id Microsoft.AzureCLI)' }
    az account show *> $null
    if ($LASTEXITCODE -ne 0) { Stop-Release 'not signed in to Azure: run  az login' }
    Write-Ok 'signed in to Azure'
}
if (-not $NoHandOff) {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Stop-Release 'GitHub CLI missing (winget install -e --id GitHub.cli), or pass -NoHandOff' }
    gh auth status *> $null
    if ($LASTEXITCODE -ne 0) { Stop-Release 'not signed in to GitHub: run  gh auth login' }
    Write-Ok 'signed in to GitHub'
}

# --- 2. Gates ----------------------------------------------------------------------
$version = (Get-Content (Join-Path $win 'VERSION') -Raw).Trim()
Write-Step "checking the tree and version $version"
$branch = git -C $repo rev-parse --abbrev-ref HEAD
$dirty = git -C $repo status --porcelain
git -C $repo fetch -q origin main 2>$null
$fetched = $LASTEXITCODE -eq 0
$pushed = (git -C $repo rev-parse HEAD) -eq (git -C $repo rev-parse origin/main)
$tree = if (-not $fetched) { "couldn't fetch origin/main to check it's pushed" } elseif ($branch -ne 'main') { "on $branch, not main" } elseif ($dirty) { 'uncommitted changes' } elseif (-not $pushed) { 'main is not pushed (or is behind origin)' } else { $null }
if ($tree) { if ($DryRun) { Write-Warn "tree: $tree" } else { Stop-Release "tree: $tree" } } else { Write-Ok 'clean, pushed main' }

try {
    $resp = Invoke-WebRequest "$site/latest-windows.json" -Headers @{ 'Cache-Control' = 'no-cache' } -SkipHttpErrorCheck -TimeoutSec 15
    $status = [int]$resp.StatusCode; $body = [string]$resp.Content
} catch { $status = 0; $body = '' }
$gate = Test-ReleaseVersion -New $version -LiveStatus $status -LiveBody $body -FirstRelease:$FirstRelease
if ($gate.Ok) { Write-Ok $gate.Message } elseif ($DryRun) { Write-Warn $gate.Message } else { Stop-Release $gate.Message }
Add-Note "version: $version"

# --- 3. Build, sign and pack each architecture --------------------------------------
# A dry run never shares a folder with a real release.
$out = Join-Path $win ($DryRun ? "release\dryrun-$version" : "release\$version")
$work = Join-Path $win 'artifacts\release'
Remove-Item $out, $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $out, $work | Out-Null
$metadata = Join-Path $win 'signing\metadata.json'
$signArgs = if ($dlib) { "/fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib `"$($dlib.FullName)`" /dmdf `"$metadata`"" }
$verifyList = [Collections.Generic.List[string]]::new()
$assets = @{}

foreach ($arch in $archs) {
    $publish = Join-Path $work "$arch\publish"
    Write-Step "publishing $arch (self-contained)"
    # The share target first, then the app into the same folder: the runtime files they share are identical,
    # and each exe keeps its own deps.json and runtimeconfig.json.
    foreach ($project in 'Capture.Share', 'Capture.App') {
        dotnet publish (Join-Path $win "src\$project") -c Release -r "win-$arch" --self-contained true -o $publish `
            -p:DebugType=None -p:DebugSymbols=false -nologo -v:quiet *> (Join-Path $work "$arch-publish-$project.log")
        if ($LASTEXITCODE -ne 0) { Stop-Release "publish $project $arch failed, see windows\artifacts\release\$arch-publish-$project.log" }
    }
    Write-Ok "published $arch"

    Write-Step "packing the share package ($arch)"
    $stage = Join-Path $work "$arch\share"
    Copy-Item (Join-Path $win 'packaging\share') $stage -Recurse
    $manifest = Join-Path $stage 'AppxManifest.xml'
    (Get-Content $manifest -Raw).Replace('__VERSION__', "$version.0") | Set-Content $manifest -NoNewline
    $missing = @(Get-MissingShareFiles -PublishDir $publish -Manifest $manifest)
    if ($missing.Count -gt 0) { Stop-Release "the publish folder has no $($missing -join ', '): the share target couldn't start ($arch)" }
    # resources.pri indexes the scale- and targetsize-qualified logos, which the share flyout asks for.
    $priConfig = Join-Path $work 'priconfig.xml'
    & $makepri createconfig /cf $priConfig /dq en-US /pv 10.0.0 /o *> (Join-Path $work "$arch-makepri.log")
    if ($LASTEXITCODE -eq 0) { & $makepri new /pr $stage /cf $priConfig /mn $manifest /of (Join-Path $stage 'resources.pri') /o *>> (Join-Path $work "$arch-makepri.log") }
    if ($LASTEXITCODE -ne 0) { Stop-Release "makepri failed, see windows\artifacts\release\$arch-makepri.log" }
    $missing = @(Get-MissingPackageFiles -Stage $stage)
    if ($missing.Count -gt 0) { Stop-Release "the share package has no $($missing -join ', ') ($arch; CAPTURE_WRITE_ICON=1 on AppIconArtTests renders the logos)" }
    $msix = Join-Path $publish 'Capture.Share.msix'
    & $makeappx pack /d $stage /p $msix /nv /o *> (Join-Path $work "$arch-makeappx.log")
    if ($LASTEXITCODE -ne 0) { Stop-Release "makeappx failed, see windows\artifacts\release\$arch-makeappx.log" }
    # The package's logos, also beside Capture.Share.exe: a package with external location may read them there.
    Copy-Item (Join-Path $stage 'Assets') (Join-Path $publish 'Assets') -Recurse -Force
    Write-Ok "Capture.Share.msix ($arch)"

    $ours = 'Capture.exe', 'Capture.dll', 'Capture.Core.dll', 'Capture.Shared.dll', 'Capture.Share.exe', 'Capture.Share.dll', 'Capture.Share.msix' | ForEach-Object { Join-Path $publish $_ }
    if ($DryRun) { Write-Warn "not signing $arch (dry run)" }
    else {
        Write-Step "signing our files ($arch)"
        pwsh -NoProfile -File (Join-Path $PSScriptRoot 'sign.ps1') @ours *> (Join-Path $work "$arch-sign.log")
        if ($LASTEXITCODE -ne 0) { Stop-Release "signing $arch failed, see windows\artifacts\release\$arch-sign.log" }
        Write-Ok "signed Capture.exe, Capture.Share.exe, their DLLs and the share package ($arch)"
    }
    $ours | ForEach-Object { $verifyList.Add($_) }

    Write-Step "vpk pack ($arch)"
    $vpk = @('vpk', 'pack', '--packId', $packId, '--packVersion', $version, '--packDir', $publish, '--mainExe', 'Capture.exe',
        '--packTitle', $script:ProductName, '--packAuthors', $script:Publisher, '--icon', (Join-Path $win 'src\Capture.App\Assets\AppIcon.ico'),
        '--channel', "win-$arch", '--runtime', "win-$arch", '--outputDir', $out, '--shortcuts', 'StartMenuRoot', '--noPortable')
    if ($signArgs) { $vpk += @('--signParams', $signArgs) }
    Push-Location $win
    dotnet @vpk *> (Join-Path $work "$arch-vpk.log")
    $packed = $LASTEXITCODE -eq 0
    Pop-Location
    if (-not $packed) { Stop-Release "vpk pack $arch failed, see windows\artifacts\release\$arch-vpk.log" }
    $setup = Get-ChildItem $out -Filter "*win-$arch-Setup.exe" | Select-Object -First 1
    if (-not $setup) { Stop-Release "vpk made no Setup.exe for $arch" }
    $named = Join-Path $out (Get-SetupName -Version $version -Arch $arch)
    Move-Item $setup.FullName $named -Force
    $verifyList.Add($named)
    # Update.exe and everything vpk signed inside the package: unpack it and check those too.
    $nupkg = Get-ChildItem $out -Filter "*-win-$arch-full.nupkg" | Select-Object -First 1
    if (-not $nupkg) { Stop-Release "vpk made no full package for $arch" }
    $unpacked = Join-Path $work "$arch\nupkg"
    Expand-Archive -LiteralPath (Copy-Item $nupkg.FullName (Join-Path $work "$arch.zip") -PassThru).FullName -DestinationPath $unpacked -Force
    Get-ChildItem $unpacked -Recurse -File | Where-Object { $_.Extension -eq '.exe' -or $_.Name -like 'Capture*.dll' -or $_.Name -like 'Velopack*.dll' } |
        ForEach-Object { $verifyList.Add($_.FullName) }
    $assets[$arch] = @{ Url = "$site/windows/$(Split-Path $named -Leaf)"; Size = (Get-Item $named).Length }
    Write-Ok "$(Split-Path $named -Leaf) ($([math]::Round((Get-Item $named).Length / 1MB, 1)) MB)"
}

# --- 4. Verify every signature --------------------------------------------------------
if ($DryRun) { Write-Warn 'signatures not checked (dry run)' }
else {
    Write-Step "verifying $($verifyList.Count) signatures"
    $results = foreach ($file in $verifyList) {
        & $signtool verify /pa /v $file *> $null
        $code = $LASTEXITCODE
        $signer = Get-Signer $file
        @{ File = $file; ExitCode = $code; Signer = $signer }
    }
    $bad = @(Get-UnsignedFiles $results)
    if ($bad.Count -gt 0) { $bad | ForEach-Object { Write-Fail "not signed by ${script:Publisher}: $_" }; Stop-Release "$($bad.Count) file(s) not signed by $script:Publisher" }
    Write-Ok "all $($verifyList.Count) signed by $script:Publisher"
    Add-Note "signatures: $($verifyList.Count) verified ($script:Publisher)"
}

# --- 5. latest-windows.json -----------------------------------------------------------
$latest = New-LatestJson -Version $version -PublishedAt ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds()) -Assets $assets
Set-Content (Join-Path $out 'latest-windows.json') $latest
Write-Ok 'latest-windows.json written'
Get-ChildItem $out | ForEach-Object { Add-Note "file: $($_.Name) ($($_.Length) bytes)" }

# --- 6. Hand-off -------------------------------------------------------------------
if ($NoHandOff) { Write-Ok "stopping before the hand-off: files are in windows\release\$version\" }
else {
    Write-Step "creating the GitHub release windows-v$version"
    $files = Get-ChildItem $out -File | ForEach-Object { $_.FullName }
    gh release create "windows-v$version" @files --repo petethered/capture-sampleimages --target main `
        --title "${script:ProductName} for Windows $version" --notes $Notes *> (Join-Path $work 'gh.log')
    if ($LASTEXITCODE -ne 0) { Stop-Release 'gh release create failed, see windows\artifacts\release\gh.log' }
    Write-Ok "handed off: windows-v$version (the Mac session uploads it, windows/docs/API-CHANGES.md)"
    Add-Note "handed off: GitHub release windows-v$version"
}

if ($DryRun) { Write-Summary 'OK (dry run: unsigned, not for release)' } elseif ($NoHandOff) { Write-Summary 'OK (not handed off)' } else { Write-Summary 'OK' }
