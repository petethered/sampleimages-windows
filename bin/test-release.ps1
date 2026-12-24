#Requires -Version 7
<#
.SYNOPSIS
  Tests release-lib.ps1: the version gate, latest-windows.json and the signature check. check.ps1 runs it.
#>
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\lib.ps1"
. "$PSScriptRoot\release-lib.ps1"
$script:failures = 0
$script:passes = 0
function Assert-That([string]$Name, [scriptblock]$Test) {
    try {
        if (& $Test) { $script:passes++; Write-Ok $Name } else { $script:failures++; Write-Fail $Name }
    } catch { $script:failures++; Write-Fail "$Name ($($_.Exception.Message))" }
}

Write-Banner 'Capture release-lib tests'

$live = '{"version":"1.0.0","publishedAt":1797300000,"x64":{"url":"u","size":1},"arm64":{"url":"u","size":1}}'
Assert-That 'newer version passes' { (Test-ReleaseVersion -New '1.0.1' -LiveStatus 200 -LiveBody $live).Ok }
Assert-That 'same version stops' { -not (Test-ReleaseVersion -New '1.0.0' -LiveStatus 200 -LiveBody $live).Ok }
Assert-That 'older version stops' { -not (Test-ReleaseVersion -New '0.9.9' -LiveStatus 200 -LiveBody $live).Ok }
Assert-That '1.0.10 is newer than 1.0.9' { (Test-ReleaseVersion -New '1.0.10' -LiveStatus 200 -LiveBody '{"version":"1.0.9"}').Ok }
Assert-That 'missing live file needs -FirstRelease' {
    -not (Test-ReleaseVersion -New '1.0.0' -LiveStatus 404).Ok -and (Test-ReleaseVersion -New '1.0.0' -LiveStatus 404 -FirstRelease).Ok
}
Assert-That 'unreadable live file stops, even with -FirstRelease' {
    -not (Test-ReleaseVersion -New '1.0.0' -LiveStatus 500 -FirstRelease).Ok -and
    -not (Test-ReleaseVersion -New '1.0.0' -LiveStatus 200 -LiveBody 'not json' -FirstRelease).Ok
}
Assert-That '-FirstRelease with a live file stops' { -not (Test-ReleaseVersion -New '1.0.1' -LiveStatus 200 -LiveBody $live -FirstRelease).Ok }
Assert-That 'version must be x.y.z' { -not (Test-ReleaseVersion -New '1.0' -LiveStatus 404 -FirstRelease).Ok }

$json = New-LatestJson -Version '1.0.0' -PublishedAt 1797400000 -Assets @{
    x64 = @{ Url = 'https://sampleimages.com/download/windows/SampleImages-1.0.0-x64-Setup.exe'; Size = 100 }
    arm64 = @{ Url = 'https://sampleimages.com/download/windows/SampleImages-1.0.0-arm64-Setup.exe'; Size = 90 }
} | ConvertFrom-Json
Assert-That 'latest json shape' {
    $json.version -eq '1.0.0' -and $json.publishedAt -eq 1797400000 -and
    $json.x64.url -like '*x64-Setup.exe' -and $json.x64.size -eq 100 -and $json.arm64.size -eq 90 -and
    @($json.PSObject.Properties.Name).Count -eq 4
}
Assert-That 'setup name is versioned' { (Get-SetupName -Version '1.2.3' -Arch 'arm64') -eq 'SampleImages-1.2.3-arm64-Setup.exe' }
Assert-That 'releases go to sampleimages.com' { $script:DownloadSite -eq 'https://sampleimages.com/download' }
Assert-That 'the installer and shortcut say SampleImages' { $script:ProductName -eq 'SampleImages' }

$pub = Join-Path ([IO.Path]::GetTempPath()) "capture-pub-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $pub | Out-Null
$manifest = Join-Path $pub 'AppxManifest.xml'
function Set-Executable([string]$Exe) {
    Set-Content $manifest "<Package xmlns=`"http://schemas.microsoft.com/appx/manifest/foundation/windows10`"><Applications><Application Id=`"Capture`" Executable=`"$Exe`" /></Applications></Package>"
}
Set-Executable 'Capture.Share.exe'
Assert-That 'a publish folder without the share target stops the release' {
    $missing = @(Get-MissingShareFiles -PublishDir $pub -Manifest $manifest)
    $need = 'Capture.Share.exe', 'Capture.Share.dll', 'Capture.Shared.dll', 'Capture.Share.deps.json', 'Capture.Share.runtimeconfig.json'
    @($need | Where-Object { $missing -notcontains $_ }).Count -eq 0
}
Assert-That 'a complete publish folder passes' {
    'Capture.Share.exe', 'Capture.Share.dll', 'Capture.Shared.dll', 'Capture.Share.deps.json', 'Capture.Share.runtimeconfig.json' | ForEach-Object { Set-Content (Join-Path $pub $_) 'x' }
    @(Get-MissingShareFiles -PublishDir $pub -Manifest $manifest).Count -eq 0
}
Assert-That 'the manifest''s Executable must be in the publish folder' {
    Set-Executable 'Other.exe'
    @(Get-MissingShareFiles -PublishDir $pub -Manifest $manifest) -contains 'Other.exe'
}
Remove-Item $pub -Recurse -Force

$stage = Join-Path ([IO.Path]::GetTempPath()) "capture-stage-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory (Join-Path $stage 'Assets') | Out-Null
Copy-Item (Join-Path $PSScriptRoot '..\packaging\share\AppxManifest.xml') $stage
Assert-That 'a share stage without resources.pri or its logos stops the release' {
    $missing = @(Get-MissingPackageFiles -Stage $stage)
    $missing -contains 'resources.pri' -and $missing -contains 'Assets\Square44x44Logo.png' -and $missing -contains 'Assets\StoreLogo.png'
}
Assert-That 'a share stage needs the flyout''s target-size logos' {
    @(Get-MissingPackageFiles -Stage $stage) -contains 'Assets\Square44x44Logo.targetsize-16_altform-unplated.png'
}
Assert-That 'a complete share stage passes' {
    Copy-Item (Join-Path $PSScriptRoot '..\packaging\share\Assets\*') (Join-Path $stage 'Assets')
    Set-Content (Join-Path $stage 'resources.pri') 'x'
    @(Get-MissingPackageFiles -Stage $stage).Count -eq 0
}
Remove-Item $stage -Recurse -Force

$signed = @(
    @{ File = 'a.exe'; ExitCode = 0; Signer = 'MEEZER LLC' },
    @{ File = 'b.dll'; ExitCode = 0; Signer = 'MEEZER LLC' }
)
Assert-That 'all signed passes' { @(Get-UnsignedFiles $signed).Count -eq 0 }
Assert-That 'unsigned file stops the release' {
    $bad = @(Get-UnsignedFiles ($signed + @(@{ File = 'Setup.exe'; ExitCode = 1; Signer = '' })))
    @($bad).Count -eq 1 -and $bad[0] -eq 'Setup.exe'
}
Assert-That 'someone else''s signature stops the release' {
    @(Get-UnsignedFiles @(@{ File = 'c.exe'; ExitCode = 0; Signer = 'Contoso' })).Count -eq 1
}

Add-Note "release-lib tests: $script:passes passed, $script:failures failed"
if ($script:failures -eq 0) { Write-Summary 'OK' } else { Write-Summary 'FAIL' }
exit $script:failures
