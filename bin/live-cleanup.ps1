#Requires -Version 7
<#
.SYNOPSIS
  Cleans up after a live test: deletes the test account's captures that this PC made, signs this
  PC's test devices out on the server, and removes the local sign-in. Refuses to touch any account
  but the test account named in credentials\capture-test-account.txt. Never prints the token. Verbose; ends with a SUMMARY block.
.PARAMETER DataDir
  The app's data folder whose records.json lists the captures to delete (default %LOCALAPPDATA%\Capture).
.PARAMETER WhatIf
  Show what would be deleted, and delete nothing.
.EXAMPLE
  windows\bin\live-cleanup.ps1 -WhatIf
  windows\bin\live-cleanup.ps1 -DataDir $env:TEMP\capture-live
#>
param(
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'Capture'),
    [switch]$WhatIf
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\lib.ps1"
Write-Banner 'Capture live cleanup'

# The only account this may touch: the test account's address, from the gitignored credentials file.
$testFile = Join-Path $PSScriptRoot '..\..\credentials\capture-test-account.txt'
$TestAccount = if (Test-Path $testFile) {
    (Get-Content $testFile | Where-Object { $_ -match '^\s*email\s*=' } | Select-Object -First 1) -replace '^\s*email\s*=\s*', ''
}
if (-not $TestAccount) { Write-Fail 'credentials\capture-test-account.txt has no email= line: nothing is safe to clean'; Write-Summary 'FAIL'; exit 1 }
$Target = 'com.meezer.capturesampleimages'
$Api = 'https://api.sampleimages.com'

Add-Type -Namespace Cleanup -Name Cred -MemberDefinition @'
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public struct CREDENTIAL { public uint Flags; public uint Type; public System.IntPtr TargetName; public System.IntPtr Comment;
  public long LastWritten; public uint CredentialBlobSize; public System.IntPtr CredentialBlob; public uint Persist;
  public uint AttributeCount; public System.IntPtr Attributes; public System.IntPtr TargetAlias; public System.IntPtr UserName; }
[System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern bool CredReadW(string target, uint type, uint flags, out System.IntPtr cred);
[System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern bool CredDeleteW(string target, uint type, uint flags);
[System.Runtime.InteropServices.DllImport("advapi32.dll")]
public static extern void CredFree(System.IntPtr cred);
public static string Read(string target) {
  System.IntPtr p; if (!CredReadW(target, 1, 0, out p)) return null;
  try { var c = (CREDENTIAL)System.Runtime.InteropServices.Marshal.PtrToStructure(p, typeof(CREDENTIAL));
        var b = new byte[c.CredentialBlobSize]; System.Runtime.InteropServices.Marshal.Copy(c.CredentialBlob, b, 0, b.Length);
        return System.Text.Encoding.UTF8.GetString(b); }
  finally { CredFree(p); } }
'@

$deletedCaptures = 0; $deletedDevices = 0; $failed = 0

Write-Step "reading the sign-in from Credential Manager ($Target)"
$token = [Cleanup.Cred]::Read($Target)
if (-not $token) {
    Write-Ok 'not signed in: nothing to clean up on the server'
    Add-Note 'signed in: no'
    Write-Summary 'OK (not signed in)'
    exit 0
}
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/json' }

Write-Step 'checking which account this is'
try { $me = (Invoke-RestMethod "$Api/api/me" -Headers $headers).data }
catch { Write-Fail "GET /api/me failed: $($_.Exception.Response.StatusCode)"; Write-Summary 'FAIL'; exit 1 }
if ($me.email -ne $TestAccount) {
    Write-Fail "signed in as another account, not ${TestAccount}: refusing to delete anything"
    Write-Summary 'FAIL (not the test account)'
    exit 1
}
Write-Ok "signed in as $TestAccount"; Add-Note "account: $TestAccount"

# --- Captures this PC made ----------------------------------------------------------------
$records = Join-Path $DataDir 'records.json'
$ids = @()
if (Test-Path $records) {
    $ids = @((Get-Content $records -Raw | ConvertFrom-Json) | Where-Object { $_.remote.publicId } | ForEach-Object { $_.remote.publicId } | Select-Object -Unique)
}
Write-Step "$($ids.Count) uploaded capture(s) listed in $records"
foreach ($id in $ids) {
    if ($WhatIf) { Write-Host "  would delete capture $id"; continue }
    try {
        Invoke-RestMethod -Method Delete "$Api/api/capture/$id" -Headers $headers | Out-Null
        Write-Ok "deleted capture $id"; $deletedCaptures++
    } catch {
        $code = [int]$_.Exception.Response.StatusCode
        if ($code -eq 404) { Write-Ok "capture $id was already gone" }
        else { Write-Fail "capture $id not deleted ($code)"; $failed++ }
    }
}
Add-Note "captures deleted: $deletedCaptures of $($ids.Count)"

# --- This PC's devices (last: deleting the device revokes the token) -----------------------
$deviceName = "Windows · $env:COMPUTERNAME"
Write-Step "devices named ""$deviceName"""
$devices = @((Invoke-RestMethod "$Api/api/device" -Headers $headers).data | Where-Object { $_.name -eq $deviceName })
foreach ($device in $devices) {
    if ($WhatIf) { Write-Host "  would sign out device $($device.id)"; continue }
    try {
        Invoke-RestMethod -Method Delete "$Api/api/device/$($device.id)" -Headers $headers | Out-Null
        Write-Ok "signed out device $($device.id)"; $deletedDevices++
    } catch {
        $code = [int]$_.Exception.Response.StatusCode
        # The device holding this token goes last and may answer 401 once it's revoked.
        if ($code -in 401, 404) { Write-Ok "device $($device.id) signed out" ; $deletedDevices++ }
        else { Write-Fail "device $($device.id) not signed out ($code)"; $failed++ }
    }
}
Add-Note "devices signed out: $deletedDevices of $($devices.Count)"

if (-not $WhatIf) {
    Write-Step 'removing the local sign-in'
    [void][Cleanup.Cred]::CredDeleteW($Target, 1, 0)
    Write-Ok 'local sign-in removed'; Add-Note 'local sign-in: removed'
}

$token = $null
if ($failed -eq 0) { Write-Summary ($WhatIf ? 'OK (what-if: nothing deleted)' : 'OK') } else { Write-Summary 'FAIL' }
exit $failed
