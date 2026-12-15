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
