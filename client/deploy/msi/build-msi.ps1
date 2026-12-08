<#
.SYNOPSIS
  Builds LevelPrintClient.msi (publish + wix build). Signing is NOT done here: in CI the exe/scripts
  are signed by SignPath before this step and the MSI after it (see .github/workflows/build.yml).
.DESCRIPTION
  Requires the WiX v5 global tool + extensions:
     dotnet tool install --global wix --version 5.0.2
     wix extension add -g WixToolset.Util.wixext/5.0.2
     wix extension add -g WixToolset.UI.wixext/5.0.2
  Version: deploy\version.txt (exe and MSI get the same number).
  -SkipPublish: use the files already in deploy\publish (CI: the SignPath-signed exe + scripts).
#>
param(
    [switch]$SkipPublish,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$msiDir     = $PSScriptRoot
$deployDir  = Split-Path $msiDir -Parent
$publishDir = Join-Path $deployDir "publish"
$outMsi     = Join-Path $msiDir "LevelPrintClient.msi"
$version    = (Get-Content (Join-Path $deployDir "version.txt") -TotalCount 1).Trim()
[void][version]$version   # fails right away on an invalid number

if (-not $SkipPublish) {
    & (Join-Path $deployDir "publish.ps1") -Configuration $Configuration -Version $version
    # Install/uninstall custom actions + updater go into INSTALLFOLDER with the exe.
    foreach ($f in "ca-install.ps1", "ca-uninstall.ps1", "update-check.ps1") {
        Copy-Item (Join-Path $msiDir $f) -Destination $publishDir -Force
    }
}
foreach ($f in "LevelPrintClient.exe", "ca-install.ps1", "ca-uninstall.ps1", "update-check.ps1") {
    if (-not (Test-Path (Join-Path $publishDir $f))) { throw "$f ontbreekt in $publishDir." }
}

# App icon next to Package.wxs for the shortcut / Apps & features (SourceFile="app.ico", via bindpath).
Copy-Item (Join-Path $deployDir "..\app.ico") -Destination (Join-Path $msiDir "app.ico") -Force

Write-Host "wix build (v$version) ..." -ForegroundColor Cyan
wix build (Join-Path $msiDir "Package.wxs") `
    -ext WixToolset.Util.wixext `
    -ext WixToolset.UI.wixext `
    -arch x64 `
    -bindpath "$msiDir" `
    -d PublishDir="$publishDir" `
    -d ProductVersion="$version" `
    -o $outMsi
if ($LASTEXITCODE -ne 0) { throw "wix build mislukte (exit $LASTEXITCODE)." }

Write-Host "Klaar: $outMsi (v$version)" -ForegroundColor Green
