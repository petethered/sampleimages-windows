<#
.SYNOPSIS
  Checks that this Windows machine can build Capture for Windows. Verbose; ends with a SUMMARY block.
.PARAMETER Install
  winget-install the tools that are missing (Git, GitHub CLI, .NET 10 SDK).
.EXAMPLE
  windows\bin\setup.ps1
  windows\bin\setup.ps1 -Install
#>
param([switch]$Install)
$ErrorActionPreference = 'Continue'

# Windows ships PowerShell 5.1; every Capture script needs PowerShell 7. This block runs under 5.1
# (so this file has no #Requires line and stays plain ASCII): it installs PowerShell 7 with -Install,
# then runs this script again in it.
if ($PSVersionTable.PSVersion.Major -lt 7) {
    Write-Host "This is Windows PowerShell $($PSVersionTable.PSVersion). The Capture scripts need PowerShell 7." -ForegroundColor Yellow
    $pwsh = Get-Command pwsh -ErrorAction SilentlyContinue
    if (-not $pwsh -and $Install) {
        Write-Host 'Installing PowerShell 7: winget install --id Microsoft.PowerShell -e' -ForegroundColor Cyan
        winget install --id Microsoft.PowerShell -e --accept-source-agreements --accept-package-agreements
        $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
        $pwsh = Get-Command pwsh -ErrorAction SilentlyContinue
    }
    if (-not $pwsh -and (Test-Path "$env:ProgramFiles\PowerShell\7\pwsh.exe")) { $pwsh = "$env:ProgramFiles\PowerShell\7\pwsh.exe" }
    if (-not $pwsh) {
        Write-Host 'PowerShell 7 is not installed. Run  windows\bin\setup.ps1 -Install  to install it, or  winget install --id Microsoft.PowerShell -e' -ForegroundColor Red
        exit 1
    }
    Write-Host 'Running again in PowerShell 7. Use pwsh from now on.' -ForegroundColor Cyan
    $again = @('-NoProfile', '-File', $PSCommandPath)
    if ($Install) { $again += '-Install' }
    & $pwsh @again
    exit $LASTEXITCODE
}
. "$PSScriptRoot\lib.ps1"
$root = Get-RepoRoot
$failed = 0

Write-Banner 'Capture setup'

# --- Windows itself -----------------------------------------------------------
Write-Step 'Windows version and architecture'
$os = Get-CimInstance Win32_OperatingSystem
$build = [int]$os.BuildNumber
$arch = $env:PROCESSOR_ARCHITECTURE
Add-Note "windows: $($os.Caption) build $build ($arch)"
if ($build -ge 22000) { Write-Ok "$($os.Caption), build $build, $arch" }
elseif ($build -ge 19045) { Write-Warn "Windows 10 build ${build}: supported, but tray overflow and Snipping Tool behave differently from Windows 11" }
else { Write-Fail "build $build is older than Windows 10 22H2 (19045)"; $failed++ }

# --- Tools --------------------------------------------------------------------
$tools = @(
    @{ Name = 'git';    Id = 'Git.Git';                  Check = { git --version } },
    @{ Name = 'gh';     Id = 'GitHub.cli';               Check = { gh --version | Select-Object -First 1 } },
    @{ Name = 'dotnet'; Id = 'Microsoft.DotNet.SDK.10';  Check = { dotnet --version } }
)
foreach ($t in $tools) {
    Write-Step "looking for $($t.Name)"
    if (-not (Get-Command $t.Name -ErrorAction SilentlyContinue)) {
        if ($Install) {
            Write-Step "winget install --id $($t.Id) -e"
            winget install --id $t.Id -e --accept-source-agreements --accept-package-agreements
            $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
        }
    }
    if (Get-Command $t.Name -ErrorAction SilentlyContinue) {
        $v = (& $t.Check) -join ' '
        Write-Ok "$($t.Name): $v"; Add-Note "$($t.Name): $v"
    } else {
        Write-Fail "$($t.Name) is missing (winget install --id $($t.Id) -e, or rerun with -Install)"; $failed++
    }
}

# --- .NET 10 SDK specifically ---------------------------------------------------
if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    Write-Step 'checking for a .NET 10 SDK'
    $sdks = dotnet --list-sdks
    $ten = $sdks | Where-Object { $_ -match '^10\.' }
    if ($ten) { Write-Ok ".NET 10 SDK: $(($ten | Select-Object -Last 1).Split(' ')[0])" }
    else { Write-Fail ".NET 10 SDK not found (have: $($sdks -join ', '))"; $failed++ }
}

# --- Signing tools (needed from Phase 5; warnings until then) -----------------------
Write-Step 'signing tools (docs\SIGNING.md)'
$st = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match '\\x64\\' } | Select-Object -First 1
if ($st) { Write-Ok "signtool: $($st.FullName)" } else { Write-Warn 'no x64 signtool.exe yet (Windows SDK, needed for Phase 5)' }
if ((dotnet --list-runtimes 2>$null) -match 'Microsoft.NETCore.App 8\.') { Write-Ok '.NET 8 runtime present' } else { Write-Warn '.NET 8 runtime missing (the signing client needs it, Phase 5)' }
if (Get-Command az -ErrorAction SilentlyContinue) { Write-Ok 'Azure CLI present' } else { Write-Warn 'Azure CLI missing (winget install -e --id Microsoft.AzureCLI, Phase 5)' }

# --- GitHub sign-in -------------------------------------------------------------
if (Get-Command gh -ErrorAction SilentlyContinue) {
    Write-Step 'GitHub CLI sign-in'
    gh auth status *> $null
    if ($LASTEXITCODE -eq 0) { Write-Ok 'gh is signed in' ; Add-Note 'gh: signed in' }
    else { Write-Warn 'gh is not signed in: run  gh auth login' }
}

# --- Repo ---------------------------------------------------------------------------
Write-Step "repo at $root"
if (Test-Path (Join-Path $root 'windows\CLAUDE.md')) {
    $branch = git -C $root rev-parse --abbrev-ref HEAD 2>$null
    $head = git -C $root rev-parse --short HEAD 2>$null
    Write-Ok "repo found, $branch at $head"; Add-Note "repo: $branch at $head"
    $crlf = git -C $root config core.autocrlf
    if ($crlf -eq 'true') { Write-Warn 'core.autocrlf is true: run  git config core.autocrlf false  (the repo uses LF)' }
} else {
    Write-Fail "windows\CLAUDE.md not found under $root"; $failed++
}

# --- Credentials ------------------------------------------------------------------
Write-Step 'credentials\ (gitignored)'
$cred = Join-Path $root 'credentials'
$test = Join-Path $cred 'capture-test-account.txt'
if (Test-Path $test) { Write-Ok 'capture-test-account.txt present (the test account)'; Add-Note 'test account file: present' }
else { Write-Warn 'credentials\capture-test-account.txt missing: the maintainer copies it from the Mac (see windows\docs\SETUP.md)' }
foreach ($bad in 'capture-account.txt', 'capture-account-meezer.txt', 'id_rsa') {
    if (Test-Path (Join-Path $cred $bad)) { Write-Warn "credentials\$bad is on this machine but isn't needed here: remove it (SETUP.md)" }
}
$ignored = git -C $root check-ignore credentials/capture-test-account.txt 2>$null
if ($ignored) { Write-Ok 'credentials\ is gitignored' } else { Write-Fail 'credentials\ is NOT gitignored: stop and tell the maintainer'; $failed++ }

# --- Network: the live API ------------------------------------------------------------
Write-Step 'reaching https://api.sampleimages.com/api/health'
try {
    $h = Invoke-RestMethod -Uri 'https://api.sampleimages.com/api/health' -TimeoutSec 15
    if ($h.ok -or $h.data.ok) { Write-Ok 'API health: ok' ; Add-Note 'api health: ok' } else { Write-Warn "API answered, but not ok: $($h | ConvertTo-Json -Compress -Depth 3)" }
} catch { Write-Warn "API not reachable: $($_.Exception.Message)" }

# --- Clipboard sharing hint (Parallels) --------------------------------------------------
if (Get-Process -Name 'prl_tools_service', 'prl_cc' -ErrorAction SilentlyContinue) {
    Write-Warn 'running in Parallels: turn off clipboard sharing while testing the clipboard listener'
}

if ($failed -eq 0) { Write-Ok 'machine is ready'; Write-Summary 'OK' } else { Write-Fail "$failed problem(s) to fix"; Write-Summary 'FAIL' }
exit $failed
