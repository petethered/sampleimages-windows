# Shared output helpers for windows\bin scripts. Dot-source it:  . "$PSScriptRoot\lib.ps1"
# cyan = progress, green = success, yellow = warning, red = error.
# Every script ends with Write-Summary, a plain block the user pastes back to Claude.

$script:Summary = [System.Collections.Generic.List[string]]::new()
$script:Started = Get-Date

function Write-Banner([string]$Text) {
    if (Get-Command figlet -ErrorAction SilentlyContinue) { figlet $Text | ForEach-Object { Write-Host $_ -ForegroundColor Cyan } }
    else { Write-Host "==== $Text ====" -ForegroundColor Cyan }
}
function Write-Step([string]$Text) { Write-Host "▸ $Text" -ForegroundColor Cyan }
function Write-Ok([string]$Text)   { Write-Host "✓ $Text" -ForegroundColor Green }
function Write-Warn([string]$Text) { Write-Host "⚠ $Text" -ForegroundColor Yellow; $script:Summary.Add("warning: $Text") }
function Write-Fail([string]$Text) { Write-Host "✗ $Text" -ForegroundColor Red; $script:Summary.Add("error: $Text") }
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
