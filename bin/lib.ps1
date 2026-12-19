# Shared output helpers for windows\bin scripts. Dot-source it:  . "$PSScriptRoot\lib.ps1"
# cyan = progress, green = success, yellow = warning, red = error.
# Every script ends with Write-Summary, a plain block the user pastes back to Claude.

$script:Summary = [System.Collections.Generic.List[string]]::new()
$script:Started = Get-Date

function Write-Banner([string]$Text) {
    if (Get-Command figlet -ErrorAction SilentlyContinue) { figlet $Text | ForEach-Object { Write-Host $_ -ForegroundColor Cyan } }
    else { Write-Host "==== $Text ====" -ForegroundColor Cyan }
}
# The symbols are built from code points so this file stays plain ASCII: Windows PowerShell 5.1
# reads a BOM-less script as ANSI, where UTF-8 symbols turn into stray quote characters.
$script:SymStep = [char]0x25B8; $script:SymOk = [char]0x2713; $script:SymWarn = [char]0x26A0; $script:SymFail = [char]0x2717
function Write-Step([string]$Text) { Write-Host "$script:SymStep $Text" -ForegroundColor Cyan }
function Write-Ok([string]$Text)   { Write-Host "$script:SymOk $Text" -ForegroundColor Green }
function Write-Warn([string]$Text) { Write-Host "$script:SymWarn $Text" -ForegroundColor Yellow; $script:Summary.Add("warning: $Text") }
function Write-Fail([string]$Text) { Write-Host "$script:SymFail $Text" -ForegroundColor Red; $script:Summary.Add("error: $Text") }
function Add-Note([string]$Text)   { $script:Summary.Add($Text) }

function Write-Summary([string]$Status) {
    $took = [int]((Get-Date) - $script:Started).TotalSeconds
    Write-Host ""
    Write-Host "===== SUMMARY (paste back to Claude) ====="
    Write-Host "result: $Status"
    Write-Host "took: ${took}s"
    foreach ($line in $script:Summary) { Write-Host $line }
}

# The repo root (two levels up from windows\bin).
function Get-RepoRoot { (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path }
# The Windows app's own folder (the one holding bin\): windows\ in the monorepo, the root of the public repo.
function Get-WindowsRoot { (Resolve-Path (Join-Path $PSScriptRoot '..')).Path }

# The x64 Azure.CodeSigning.Dlib.dll that signtool loads (docs\SIGNING.md). Newer client tools put it at the top
# of their folder rather than under x64\, so it's picked by its PE machine type (0x8664), not by its path.
function Find-SigningDlib {
    $roots = @("$env:LOCALAPPDATA\Microsoft\MicrosoftArtifactSigningClientTools", "$env:LOCALAPPDATA\Microsoft\MicrosoftTrustedSigningClientTools",
               "${env:ProgramFiles}\Microsoft\ArtifactSigningClientTools", "${env:ProgramFiles(x86)}\Microsoft\ArtifactSigningClientTools")
    $roots | Where-Object { Test-Path $_ } |
        ForEach-Object { Get-ChildItem $_ -Recurse -Filter Azure.CodeSigning.Dlib.dll -ErrorAction SilentlyContinue } |
        Where-Object {
            $bytes = [IO.File]::ReadAllBytes($_.FullName)
            $pe = [BitConverter]::ToInt32($bytes, 0x3c)
            [BitConverter]::ToUInt16($bytes, $pe + 4) -eq 0x8664
        } | Select-Object -First 1
}

# The signer every release file must carry.
$script:Publisher = 'MEEZER LLC'

# Who signed a file: the signing certificate's common name, or '' when it isn't validly signed.
function Get-Signer([string]$Path) {
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    if ($sig.Status -ne 'Valid' -or -not $sig.SignerCertificate) { return '' }
    $sig.SignerCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
}
