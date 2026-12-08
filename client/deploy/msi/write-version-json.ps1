<#
.SYNOPSIS
  Writes version.json for the built-in updater: version + SHA-256 of the FINAL (signed) MSI.
  Run it after signing, because signing changes the file's hash.
#>
param(
    [Parameter(Mandatory)][string]$Msi,
    [string]$Url = "https://levelprint.levelx.be/clientupdate/LevelPrintClient.msi",
    [string]$Out = (Join-Path (Split-Path $Msi -Parent) "version.json")
)
$ErrorActionPreference = "Stop"
$version = (Get-Content (Join-Path $PSScriptRoot "..\version.txt") -TotalCount 1).Trim()
$sig = Get-AuthenticodeSignature $Msi
$json = [ordered]@{
    version = $version
    url     = $Url
    sha256  = (Get-FileHash $Msi -Algorithm SHA256).Hash.ToLowerInvariant()
    signed  = [bool]$sig.SignerCertificate
    signer  = if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { $null }
} | ConvertTo-Json
[IO.File]::WriteAllText($Out, $json, (New-Object Text.UTF8Encoding($false)))
Write-Host "version.json: $Out" -ForegroundColor Green
$json
