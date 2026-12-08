<#
.SYNOPSIS
  Bouwt de LevelPrint-client als zelfstandige single-file .exe (geen .NET-runtime nodig op de laptop).
.DESCRIPTION
  Output komt in .\publish naast dit script. Draag die map samen met install.ps1 uit naar de laptop.
#>
param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    # Standaard uit deploy\version.txt, zodat exe en MSI altijd hetzelfde nummer dragen.
    [string]$Version = (Get-Content (Join-Path $PSScriptRoot "version.txt") -TotalCount 1).Trim()
)

$ErrorActionPreference = "Stop"
$proj = Join-Path $PSScriptRoot "..\Stapel.Client.csproj"
$out  = Join-Path $PSScriptRoot "publish"

# Schone map, zodat er geen restanten van een vorige build mee in de MSI belanden.
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

Write-Host "Publiceren van $proj ($Runtime, $Configuration, v$Version)..." -ForegroundColor Cyan
dotnet publish $proj -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:Version=$Version -p:FileVersion=$Version -p:AssemblyVersion=$Version -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish mislukte (exit $LASTEXITCODE)." }

Write-Host "Klaar. Uitvoer: $out" -ForegroundColor Green
Write-Host "Draag de inhoud van die map + install.ps1 uit naar de laptop en draai install.ps1 als administrator." -ForegroundColor Green
