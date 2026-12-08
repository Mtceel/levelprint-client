<#
.SYNOPSIS
  Installeert de LevelPrint-client op een Windows-laptop: kopieert de bestanden, maakt de virtuele
  printer "LevelPrint" (PostScript) met een RAW TCP/IP-poort naar 127.0.0.1, schrijft appsettings.json
  en zet de agent op autostart. Moet als administrator draaien.

.EXAMPLE
  .\install.ps1 -TenantId "<guid>" -ClientId "<guid>"

.EXAMPLE
  .\install.ps1 -TenantId "<guid>" -ClientId "<guid>" -ServerBaseUrl "https://levelprint.levelx.be" -ApiScope "api://<clientid>/Print.Submit"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$TenantId,
    [Parameter(Mandatory = $true)] [string]$ClientId,
    [string]$ServerBaseUrl = "https://levelprint.levelx.be",
    [string]$ApiScope = "",
    [int]$ListenPort = 9101,
    [string]$PrinterName = "LevelPrint",
    [string]$DriverName = "Microsoft PS Class Driver",
    [string]$InstallDir = (Join-Path $env:ProgramFiles "LevelPrint Client"),
    [string]$Source = $PSScriptRoot
)

$ErrorActionPreference = "Stop"

function Assert-Admin {
    $id = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    $pr = New-Object System.Security.Principal.WindowsPrincipal($id)
    if (-not $pr.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "Draai dit script als administrator."
    }
}

Assert-Admin
$portName = "LevelPrint_$ListenPort"
$exePath  = Join-Path $InstallDir "LevelPrintClient.exe"

# --- 1. bestanden kopiëren ----------------------------------------------------------------
$srcExe = Join-Path $Source "LevelPrintClient.exe"
if (-not (Test-Path $srcExe)) {
    throw "LevelPrintClient.exe niet gevonden in '$Source'. Draai eerst publish.ps1 en wijs met -Source naar de publish-map."
}
Write-Host "Bestanden kopiëren naar $InstallDir ..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item (Join-Path $Source "*") -Destination $InstallDir -Recurse -Force -Exclude @("install.ps1", "uninstall.ps1", "publish.ps1", "README.md")

# --- 2. appsettings.json schrijven --------------------------------------------------------
Write-Host "Configuratie schrijven ..." -ForegroundColor Cyan
$settings = [ordered]@{
    ServerBaseUrl        = $ServerBaseUrl
    TenantId             = $TenantId
    ClientId             = $ClientId
    ApiScope             = $ApiScope
    ListenPort           = $ListenPort
    StatusRefreshSeconds = 300
    QueueRetrySeconds    = 60
}
$settings | ConvertTo-Json | Set-Content -Path (Join-Path $InstallDir "appsettings.json") -Encoding UTF8

# --- 3. printerdriver + RAW-poort + printer ----------------------------------------------
Write-Host "PostScript-driver controleren ($DriverName) ..." -ForegroundColor Cyan
if (-not (Get-PrinterDriver -Name $DriverName -ErrorAction SilentlyContinue)) {
    try { Add-PrinterDriver -Name $DriverName -ErrorAction Stop }
    catch { throw "Kon driver '$DriverName' niet toevoegen. Is hij aanwezig in de driver store? ($($_.Exception.Message))" }
}

Write-Host "RAW-poort $portName -> 127.0.0.1:$ListenPort ..." -ForegroundColor Cyan
if (-not (Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue)) {
    Add-PrinterPort -Name $portName -PrinterHostAddress "127.0.0.1" -PortNumber $ListenPort
}

Write-Host "Printer '$PrinterName' ..." -ForegroundColor Cyan
$printer = Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue
if ($printer) {
    Set-Printer -Name $PrinterName -PortName $portName -DriverName $DriverName
} else {
    Add-Printer -Name $PrinterName -DriverName $DriverName -PortName $portName
}

# --- 4. autostart (alle gebruikers) -------------------------------------------------------
Write-Host "Autostart instellen ..." -ForegroundColor Cyan
$runKey = "HKLM:\Software\Microsoft\Windows\CurrentVersion\Run"
New-Item -Path $runKey -Force | Out-Null
Set-ItemProperty -Path $runKey -Name "LevelPrintClient" -Value "`"$exePath`""

# --- 5. agent starten voor de huidige gebruiker (niet wanneer SYSTEM, bv. via Intune) -----
if (-not [System.Security.Principal.WindowsIdentity]::GetCurrent().IsSystem) {
    Write-Host "Agent starten ..." -ForegroundColor Cyan
    Start-Process -FilePath $exePath
} else {
    Write-Host "Draait als SYSTEM; de agent start bij de volgende aanmelding van de gebruiker." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "LevelPrint-client geïnstalleerd." -ForegroundColor Green
Write-Host "  Printer : $PrinterName  (poort $portName -> 127.0.0.1:$ListenPort)" -ForegroundColor Green
Write-Host "  Server  : $ServerBaseUrl" -ForegroundColor Green
Write-Host "De gebruiker meldt zich 1x aan via het LevelPrint-icoon in het systeemvak." -ForegroundColor Green
