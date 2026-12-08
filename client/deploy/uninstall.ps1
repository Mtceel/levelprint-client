<#
.SYNOPSIS
  Verwijdert de LevelPrint-client: printer, poort, autostart, bestanden en (voor de huidige gebruiker)
  de lokale wachtrij/token-cache. Moet als administrator draaien.
#>
[CmdletBinding()]
param(
    [int]$ListenPort = 9101,
    [string]$PrinterName = "LevelPrint",
    [string]$InstallDir = (Join-Path $env:ProgramFiles "LevelPrint Client"),
    [switch]$KeepUserData
)

$ErrorActionPreference = "Continue"

$id = [System.Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object System.Security.Principal.WindowsPrincipal($id)).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Draai dit script als administrator."
}

$portName = "LevelPrint_$ListenPort"

Write-Host "Agent stoppen ..." -ForegroundColor Cyan
Get-Process -Name "LevelPrintClient" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

Write-Host "Printer en poort verwijderen ..." -ForegroundColor Cyan
if (Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue) { Remove-Printer -Name $PrinterName -ErrorAction SilentlyContinue }
if (Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue) { Remove-PrinterPort -Name $portName -ErrorAction SilentlyContinue }

Write-Host "Autostart verwijderen ..." -ForegroundColor Cyan
Remove-ItemProperty -Path "HKLM:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "LevelPrintClient" -ErrorAction SilentlyContinue
Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "LevelPrintClient" -ErrorAction SilentlyContinue

Write-Host "Bestanden verwijderen ..." -ForegroundColor Cyan
if (Test-Path $InstallDir) { Remove-Item -Path $InstallDir -Recurse -Force -ErrorAction SilentlyContinue }

if (-not $KeepUserData) {
    $userData = Join-Path $env:LOCALAPPDATA "LevelPrint"
    if (Test-Path $userData) { Remove-Item -Path $userData -Recurse -Force -ErrorAction SilentlyContinue }
    Write-Host "Let op: lokale data/token-cache is enkel voor de HUIDIGE gebruiker verwijderd." -ForegroundColor Yellow
}

Write-Host "LevelPrint-client verwijderd." -ForegroundColor Green
