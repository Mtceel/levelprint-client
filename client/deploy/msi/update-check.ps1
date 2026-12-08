<#
  LevelPrint-client zelf-update. Draait als SYSTEM via een geplande taak (geen UAC). Checkt de server
  op een nieuwere MSI en installeert die stil. Publiceren van een update = een nieuwe MSI + version.json
  in de map achter {ServerBaseUrl}/clientupdate plaatsen (server-side bind-mount).
#>
$ErrorActionPreference = "Stop"
$reg = "HKLM:\SOFTWARE\LevelPrint"
try { $cfg = Get-ItemProperty -Path $reg -ErrorAction Stop } catch { exit 0 }

$server = [string]$cfg.ServerBaseUrl
if ([string]::IsNullOrWhiteSpace($server)) { exit 0 }
$base = $server.TrimEnd('/')
$installed = [string]$cfg.InstalledVersion

$logDir = Join-Path $env:ProgramData "LevelPrint"
try { New-Item -ItemType Directory -Force -Path $logDir | Out-Null } catch {}
$log = Join-Path $logDir "update.log"
function Write-Log($m) { try { "$(Get-Date -Format s)  $m" | Add-Content -Path $log } catch {} }

try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch {}

try {
    $info = Invoke-RestMethod -Uri "$base/clientupdate/version.json" -TimeoutSec 30 -UseBasicParsing
} catch {
    Write-Log "versie-check mislukt: $($_.Exception.Message)"
    exit 0
}

$remote = [string]$info.version
if ([string]::IsNullOrWhiteSpace($remote)) { exit 0 }
try {
    $rv = [version]$remote
    $iv = if ([string]::IsNullOrWhiteSpace($installed)) { [version]"0.0.0.0" } else { [version]$installed }
} catch { Write-Log "versienummer onleesbaar ($remote / $installed)"; exit 0 }

if ($rv -le $iv) { exit 0 }   # al up-to-date

$url = [string]$info.url
if ([string]::IsNullOrWhiteSpace($url)) { $url = "$base/clientupdate/LevelPrintClient.msi" }
$tmp = Join-Path $env:TEMP ("LevelPrintClient-$remote.msi")

try {
    Write-Log "nieuwe versie $rv (geinstalleerd $iv) -> download van $url"
    Invoke-WebRequest -Uri $url -OutFile $tmp -TimeoutSec 600 -UseBasicParsing
} catch { Write-Log "download mislukt: $($_.Exception.Message)"; exit 0 }

# --- Echtheid controleren voor er iets geinstalleerd wordt -------------------------------------
# 1) SHA-256 moet overeenkomen met version.json (vangt kapotte/halve/verwisselde downloads).
$expected = [string]$info.sha256
if ([string]::IsNullOrWhiteSpace($expected)) {
    Write-Log "geen sha256 in version.json -> update geweigerd"
    Remove-Item $tmp -ErrorAction SilentlyContinue; exit 0
}
$actual = (Get-FileHash -Path $tmp -Algorithm SHA256).Hash
if ($actual -ne $expected.Trim().ToUpperInvariant()) {
    Write-Log "sha256 klopt niet (verwacht $expected, kreeg $actual) -> update geweigerd"
    Remove-Item $tmp -ErrorAction SilentlyContinue; exit 0
}

# 2) Het moet ONZE MSI zijn (zelfde UpgradeCode als Package.wxs), niet zomaar een ondertekend pakket.
$ourUpgradeCode = "{2F6B9C44-5E7A-4B2E-9C3D-8A1F0E6D2B10}"
try {
    $wi = New-Object -ComObject WindowsInstaller.Installer
    $db = $wi.GetType().InvokeMember("OpenDatabase", "InvokeMethod", $null, $wi, @($tmp, 0))
    $view = $db.GetType().InvokeMember("OpenView", "InvokeMethod", $null, $db, @("SELECT Value FROM Property WHERE Property='UpgradeCode'"))
    $view.GetType().InvokeMember("Execute", "InvokeMethod", $null, $view, $null) | Out-Null
    $rec = $view.GetType().InvokeMember("Fetch", "InvokeMethod", $null, $view, $null)
    $uc = if ($rec) { $rec.GetType().InvokeMember("StringData", "GetProperty", $null, $rec, 1) } else { "" }
    $view.GetType().InvokeMember("Close", "InvokeMethod", $null, $view, $null) | Out-Null
    $db = $null; $wi = $null
} catch { $uc = "" }
if ($uc -ne $ourUpgradeCode) {
    Write-Log "UpgradeCode van de update ($uc) is niet die van LevelPrint -> update geweigerd"
    Remove-Item $tmp -ErrorAction SilentlyContinue; exit 0
}

# 3) Is de geinstalleerde app ondertekend, dan MOET de update ook ondertekend zijn:
#    - zelfde certificaat (thumbprint), of
#    - geldig ('Valid') met dezelfde Subject (vernieuwd certificaat, bv. het jaarlijkse SignPath-cert), of
#    - eenmalige overstap van ons oude zelfondertekende cert naar SignPath Foundation (geldig).
#    'UnknownError' = hash klopt maar onvertrouwde root (oud zelfondertekend cert): enkel ok bij zelfde thumbprint.
$okStatus      = @('Valid', 'UnknownError')
$legacySelfPin = "24C24F713607C59B5ADA1E79EA71FE3E3F157DB9"   # CN=LevelPrint Code Signing (v0.8-v0.10)
$installDir = [string]$cfg.InstallDir
$currentExe = if ($installDir) { Join-Path $installDir "LevelPrintClient.exe" } else { $null }
$cur = if ($currentExe -and (Test-Path $currentExe)) { Get-AuthenticodeSignature -FilePath $currentExe } else { $null }
if ($cur -and $cur.SignerCertificate -and ($okStatus -contains [string]$cur.Status)) {
    $new = Get-AuthenticodeSignature -FilePath $tmp
    $pin = $cur.SignerCertificate.Thumbprint
    $newValid  = $new.SignerCertificate -and ([string]$new.Status -eq 'Valid')
    $samePin   = $new.SignerCertificate -and ($okStatus -contains [string]$new.Status) -and $new.SignerCertificate.Thumbprint -eq $pin
    $renewedOk = $newValid -and $new.SignerCertificate.Subject -eq $cur.SignerCertificate.Subject
    $migrateOk = $newValid -and $pin -eq $legacySelfPin -and $new.SignerCertificate.Subject -match 'SignPath Foundation'
    if (-not ($samePin -or $renewedOk -or $migrateOk)) {
        Write-Log "handtekening update niet ok ($($new.Status) / $($new.SignerCertificate.Thumbprint), verwacht $pin) -> update geweigerd"
        Remove-Item $tmp -ErrorAction SilentlyContinue; exit 0
    }
    Write-Log "handtekening ok ($($new.SignerCertificate.Thumbprint))"
} else {
    Write-Log "geinstalleerde app niet ondertekend -> enkel sha256-controle"
}

try {
    $mlog = Join-Path $logDir "update-msi.log"
    $args = @("/i", "`"$tmp`"", "/qn", "/norestart", "/l*v", "`"$mlog`"")
    $p = Start-Process msiexec.exe -ArgumentList $args -Wait -PassThru
    Write-Log "msiexec exit $($p.ExitCode) (0 of 3010 = ok)"

    # The update stopped the app; start it again (in the background) for every signed-in user, via a
    # one-off task for the Users group (we run as SYSTEM, so we can't start it in their session directly).
    if ($p.ExitCode -in 0, 3010) {
        try {
            $newDir = [string](Get-ItemProperty -Path $reg).InstallDir
            $exe = Join-Path $newDir "LevelPrintClient.exe"
            if (Test-Path $exe) {
                $users = ([Security.Principal.SecurityIdentifier]"S-1-5-32-545").Translate([Security.Principal.NTAccount]).Value
                $rt = "LevelPrint Client Restart"
                Register-ScheduledTask -TaskName $rt -Force `
                    -Action (New-ScheduledTaskAction -Execute $exe -Argument "--background") `
                    -Principal (New-ScheduledTaskPrincipal -GroupId $users -RunLevel Limited) | Out-Null
                Start-ScheduledTask -TaskName $rt
                Start-Sleep -Seconds 10
                Unregister-ScheduledTask -TaskName $rt -Confirm:$false
                Write-Log "app opnieuw gestart voor aangemelde gebruikers"
            }
        } catch { Write-Log "app herstarten mislukt: $($_.Exception.Message)" }
    }
} catch {
    Write-Log "install mislukt: $($_.Exception.Message)"
} finally {
    Remove-Item $tmp -ErrorAction SilentlyContinue
}
