<#
.SYNOPSIS
  Interim/local build: publish + sign exe/scripts + MSI + sign MSI + version.json, with a code-signing
  certificate from the local certificate store (e.g. the self-signed "LevelPrint Code Signing" cert
  that v0.8-v0.11 installs trust). Official releases are signed by SignPath in CI instead.
.EXAMPLE
  .\build-local-signed.ps1 -CertThumbprint 24C24F713607C59B5ADA1E79EA71FE3E3F157DB9
#>
param(
    [Parameter(Mandatory)][string]$CertThumbprint,
    [string]$TimestampServer = "http://timestamp.digicert.com"
)
$ErrorActionPreference = "Stop"
$msiDir     = $PSScriptRoot
$deployDir  = Split-Path $msiDir -Parent
$publishDir = Join-Path $deployDir "publish"

$cert = Get-ChildItem Cert:\LocalMachine\My, Cert:\CurrentUser\My -CodeSigningCert |
        Where-Object Thumbprint -eq $CertThumbprint | Select-Object -First 1
if (-not $cert) { throw "Certificaat $CertThumbprint niet gevonden (of geen private key)." }

function Invoke-Sign([string[]]$Files) {
    foreach ($f in $Files) {
        $r = Set-AuthenticodeSignature -FilePath $f -Certificate $cert -HashAlgorithm SHA256 -TimestampServer $TimestampServer -ErrorAction SilentlyContinue
        if (-not $r -or -not $r.SignerCertificate) { $r = Set-AuthenticodeSignature -FilePath $f -Certificate $cert -HashAlgorithm SHA256 }
        $s = Get-AuthenticodeSignature $f
        # Self-signed: 'UnknownError' (untrusted root on this machine) is fine as long as it's our cert.
        if ($s.Status -notin 'Valid', 'UnknownError' -or $s.SignerCertificate.Thumbprint -ne $CertThumbprint) {
            throw "Handtekening niet in orde op $f ($($s.Status))."
        }
    }
}

& (Join-Path $deployDir "publish.ps1")
foreach ($f in "ca-install.ps1", "ca-uninstall.ps1", "update-check.ps1") { Copy-Item (Join-Path $msiDir $f) $publishDir -Force }
Invoke-Sign (@("LevelPrintClient.exe", "ca-install.ps1", "ca-uninstall.ps1", "update-check.ps1") | ForEach-Object { Join-Path $publishDir $_ })

& (Join-Path $msiDir "build-msi.ps1") -SkipPublish
$msi = Join-Path $msiDir "LevelPrintClient.msi"
Invoke-Sign @($msi)
& (Join-Path $msiDir "write-version-json.ps1") -Msi $msi
