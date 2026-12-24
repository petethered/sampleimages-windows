# Helpers for release.ps1, kept apart so test-release.ps1 can check them (as mac/bin/release-lib.sh).

# The name people read (installer, Start-menu shortcut, download names) and where releases are served.
# The package ID, channels and Capture.exe keep the old name: an installed 1.0.0 finds updates by them.
$script:ProductName = 'SampleImages'
$script:DownloadSite = 'https://sampleimages.com/download'

<#
  The version gate. The new version must be x.y.z and above the live latest-windows.json, like the Mac's
  rule. A missing live file (404) is only allowed with -FirstRelease; an unreadable one always stops,
  rather than assume a first release.
#>
function Test-ReleaseVersion([string]$New, [int]$LiveStatus, [string]$LiveBody = '', [switch]$FirstRelease) {
    if ($New -notmatch '^\d+\.\d+\.\d+$') { return @{ Ok = $false; Message = "windows/VERSION must be x.y.z, not '$New'" } }
    if ($LiveStatus -eq 404) {
        if ($FirstRelease) { return @{ Ok = $true; Message = "first release: $New" } }
        return @{ Ok = $false; Message = 'no live latest-windows.json: pass -FirstRelease if this really is the first release' }
    }
    if ($LiveStatus -ne 200) { return @{ Ok = $false; Message = "couldn't read the live latest-windows.json (HTTP $LiveStatus)" } }
    try { $live = ($LiveBody | ConvertFrom-Json).version } catch { $live = $null }
    if ($live -notmatch '^\d+\.\d+\.\d+$') { return @{ Ok = $false; Message = "the live latest-windows.json has no readable version" } }
    if ($FirstRelease) { return @{ Ok = $false; Message = "-FirstRelease, but $live is already live" } }
    if ([version]$New -le [version]$live) { return @{ Ok = $false; Message = "windows/VERSION $New isn't above the live ${live}: bump it" } }
    return @{ Ok = $true; Message = "$New is above the live $live" }
}

<# The installer's download name. Versioned, because installers are cached for good once uploaded. #>
function Get-SetupName([string]$Version, [string]$Arch) { "${script:ProductName}-$Version-$Arch-Setup.exe" }

<#
  What the share package needs in the publish folder and isn't there: the share target's exe, dll, deps.json and runtimeconfig.json,
  and the manifest's Executable. Both projects publish into one folder, so a missing file means the share
  target would be registered but couldn't start.
#>
function Get-MissingShareFiles([string]$PublishDir, [string]$Manifest) {
    $executable = ([xml](Get-Content $Manifest -Raw)).Package.Applications.Application.Executable
    @('Capture.Share.exe', 'Capture.Share.dll', 'Capture.Shared.dll', 'Capture.Share.deps.json', 'Capture.Share.runtimeconfig.json', $executable) | Where-Object { $_ } | Select-Object -Unique |
        Where-Object { -not (Test-Path (Join-Path $PublishDir $_)) }
}

<#
  What the staged share package needs before makeappx and isn't there: resources.pri, the logos the manifest names, and the
  small logo at each target size, plated and unplated. The Win11 share flyout finds those only through resources.pri, and
  without them it showed the app's Id ("Capture") with no icon.
#>
function Get-MissingPackageFiles([string]$Stage) {
    $package = ([xml](Get-Content (Join-Path $Stage 'AppxManifest.xml') -Raw)).Package
    $visual = $package.Applications.Application.VisualElements
    $small = [IO.Path]::ChangeExtension($visual.Square44x44Logo, $null).TrimEnd('.')
    $sized = 16, 24, 32, 48, 256 | ForEach-Object { "$small.targetsize-$_.png", "$small.targetsize-${_}_altform-unplated.png" }
    @('resources.pri', $package.Properties.Logo, $visual.Square150x150Logo, $visual.Square44x44Logo) + $sized |
        Where-Object { -not (Test-Path (Join-Path $Stage $_)) }
}

<# latest-windows.json, which the web download page reads: version, publishedAt, and x64/arm64 { url, size }. #>
function New-LatestJson([string]$Version, [long]$PublishedAt, [hashtable]$Assets) {
    [ordered]@{
        version     = $Version
        publishedAt = $PublishedAt
        x64         = [ordered]@{ url = $Assets.x64.Url; size = [long]$Assets.x64.Size }
        arm64       = [ordered]@{ url = $Assets.arm64.Url; size = [long]$Assets.arm64.Size }
    } | ConvertTo-Json -Depth 3
}

<# The files whose signtool verify failed or whose signer isn't $script:Publisher (lib.ps1). Each result: @{ File; ExitCode; Signer }. #>
function Get-UnsignedFiles([object[]]$Results) {
    @($Results | Where-Object { $_.ExitCode -ne 0 -or $_.Signer -ne $script:Publisher } | ForEach-Object { $_.File })
}
