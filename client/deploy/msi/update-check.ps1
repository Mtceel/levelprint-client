<#
  LevelPrint-client zelf-update. Draait als SYSTEM via een geplande taak (geen UAC). Checkt de server
  op een nieuwere MSI en installeert die stil. Publiceren van een update = een nieuwe MSI + version.json
  in de map achter {ServerBaseUrl}/clientupdate plaatsen (server-side bind-mount).

  Voortgang staat in %ProgramData%\LevelPrint\update-status.txt ("toestand|bericht"), zodat de app kan
  tonen wat er gebeurt; details in update.log (en update-msi.log voor msiexec).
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
$statusFile = Join-Path $logDir "update-status.txt"
function Write-Log($m) { try { "$(Get-Date -Format s)  $m" | Add-Content -Path $log } catch {} }
function Set-Status([string]$state, [string]$msg) {
    try { "$state|$msg|$(Get-Date -Format s)" | Set-Content -Path $statusFile -Encoding UTF8 } catch {}
}

try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch {}

Set-Status "checking" "Zoeken naar updates..."
try {
    $info = Invoke-RestMethod -Uri "$base/clientupdate/version.json" -TimeoutSec 30 -UseBasicParsing
} catch {
    Write-Log "versie-check mislukt: $($_.Exception.Message)"
    Set-Status "failed" "Server niet bereikbaar. Probeer het later opnieuw."
    exit 0
}

$remote = [string]$info.version
if ([string]::IsNullOrWhiteSpace($remote)) { Set-Status "idle" ""; exit 0 }
try {
    $rv = [version]$remote
    $iv = if ([string]::IsNullOrWhiteSpace($installed)) { [version]"0.0.0.0" } else { [version]$installed }
} catch { Write-Log "versienummer onleesbaar ($remote / $installed)"; Set-Status "failed" "Versienummer onleesbaar."; exit 0 }

if ($rv -le $iv) { Set-Status "uptodate" "Je hebt de nieuwste versie."; exit 0 }

$url = [string]$info.url
if ([string]::IsNullOrWhiteSpace($url)) { $url = "$base/clientupdate/LevelPrintClient.msi" }
$expected = ([string]$info.sha256).Trim().ToUpperInvariant()
if ([string]::IsNullOrWhiteSpace($expected)) {
    Write-Log "geen sha256 in version.json -> update geweigerd"
    Set-Status "failed" "Update geweigerd (geen controlecode)."; exit 0
}
$tmp = Join-Path $env:TEMP ("LevelPrintClient-$remote.msi")

# --- Downloaden, met tot 3 pogingen (een onderbroken download, bv. tijdens een server-herstart,
#     geeft een verkeerde hash; dan gewoon opnieuw proberen) ------------------------------------
$ok = $false
for ($try = 1; $try -le 3 -and -not $ok; $try++) {
    try {
        Set-Status "downloading" "Versie $rv downloaden$(if ($try -gt 1) { " (poging $try)" })..."
        Write-Log "nieuwe versie $rv (geinstalleerd $iv) -> download van $url (poging $try)"
        Remove-Item $tmp -ErrorAction SilentlyContinue
        Invoke-WebRequest -Uri $url -OutFile $tmp -TimeoutSec 900 -UseBasicParsing
        $actual = (Get-FileHash -Path $tmp -Algorithm SHA256).Hash
        if ($actual -eq $expected) { $ok = $true }
        else { Write-Log "sha256 klopt niet (verwacht $expected, kreeg $actual, $((Get-Item $tmp).Length) bytes)" }
    } catch { Write-Log "download mislukt: $($_.Exception.Message)" }
    if (-not $ok -and $try -lt 3) { Start-Sleep -Seconds (20 * $try) }
}
if (-not $ok) {
    Write-Log "download na 3 pogingen niet in orde -> update geweigerd"
    Set-Status "failed" "Download mislukt. Probeer het later opnieuw."
    Remove-Item $tmp -ErrorAction SilentlyContinue; exit 0
}

# --- Echtheid controleren voor er iets geinstalleerd wordt -------------------------------------
Set-Status "verifying" "Update controleren..."
# Het moet ONZE MSI zijn (zelfde UpgradeCode als Package.wxs), niet zomaar een ondertekend pakket.
$ourUpgradeCode = "{2F6B9C44-5E7A-4B2E-9C3D-8A1F0E6D2B10}"
try {
    $wi = New-Object -ComObject WindowsInstaller.Installer
    # [string]/[int]: Join-Path returns a PSObject-wrapped string, which COM rejects with
    # DISP_E_TYPEMISMATCH (this made v0.11/v0.12 refuse every update).
    $db = $wi.GetType().InvokeMember("OpenDatabase", "InvokeMethod", $null, $wi, @([string]$tmp, [int]0))
    $view = $db.GetType().InvokeMember("OpenView", "InvokeMethod", $null, $db, @("SELECT Value FROM Property WHERE Property='UpgradeCode'"))
    $view.GetType().InvokeMember("Execute", "InvokeMethod", $null, $view, $null) | Out-Null
    $rec = $view.GetType().InvokeMember("Fetch", "InvokeMethod", $null, $view, $null)
    $uc = if ($rec) { $rec.GetType().InvokeMember("StringData", "GetProperty", $null, $rec, 1) } else { "" }
    $view.GetType().InvokeMember("Close", "InvokeMethod", $null, $view, $null) | Out-Null
    $rec = $null; $view = $null; $db = $null; $wi = $null
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()          # release the MSI file handle before msiexec
} catch { $uc = ""; Write-Log "UpgradeCode lezen mislukt: $($_.Exception.Message)" }
if ($uc -ne $ourUpgradeCode) {
    Write-Log "UpgradeCode van de update ($uc) is niet die van LevelPrint -> update geweigerd"
    Set-Status "failed" "Update geweigerd (geen LevelPrint-pakket)."
    Remove-Item $tmp -ErrorAction SilentlyContinue; exit 0
}

# Is de geinstalleerde app ondertekend, dan MOET de update ook ondertekend zijn:
#  - zelfde certificaat (thumbprint), of
#  - geldig ('Valid') met dezelfde Subject (vernieuwd certificaat, bv. het jaarlijkse SignPath-cert), of
#  - eenmalige overstap van ons oude zelfondertekende cert naar SignPath Foundation (geldig).
# 'UnknownError' = hash klopt maar onvertrouwde root (oud zelfondertekend cert): enkel ok bij zelfde thumbprint.
$okStatus      = @('Valid', 'UnknownError')
$legacySelfPin = "24C24F713607C59B5ADA1E79EA71FE3E3F157DB9"   # CN=LevelPrint Code Signing (v0.8+)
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
        Set-Status "failed" "Update geweigerd (handtekening klopt niet)."
        Remove-Item $tmp -ErrorAction SilentlyContinue; exit 0
    }
    Write-Log "handtekening ok ($($new.SignerCertificate.Thumbprint))"
} else {
    Write-Log "geinstalleerde app niet ondertekend -> enkel sha256-controle"
}

# --- Installeren -------------------------------------------------------------------------------
$mlog = Join-Path $logDir "update-msi.log"
try {
    Set-Status "installing" "Versie $rv installeren. LevelPrint start daarna vanzelf opnieuw..."
    # Close the app first, so msiexec can replace its files (no "files in use" / reboot needed).
    Get-Process -Name "LevelPrintClient" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2

    $code = -1
    for ($try = 1; $try -le 3; $try++) {
        $p = Start-Process msiexec.exe -ArgumentList @("/i", "`"$tmp`"", "/qn", "/norestart", "/l*v", "`"$mlog`"") -Wait -PassThru
        $code = $p.ExitCode
        Write-Log "msiexec exit $code (0 of 3010 = ok)"
        if ($code -ne 1618) { break }                           # 1618 = another install is busy: wait, retry
        Start-Sleep -Seconds 60
    }

    if ($code -in 0, 3010) {
        Set-Status "done" "Versie $rv is geinstalleerd."
    } else {
        # Put the reason in update.log, so it can be read without digging through the full msiexec log.
        try {
            $lines = Get-Content $mlog -Encoding Unicode -ErrorAction Stop
            $hits = $lines | Select-String -Pattern '-- Error \d+|Error \d{4}\.|CustomAction .* returned actual error|Return value 3' | Select-Object -First 6
            foreach ($h in $hits) { Write-Log ("  msi: " + $h.Line.Trim()) }
            $i = [Array]::FindIndex([string[]]$lines, [Predicate[string]]{ param($l) $l -match 'Return value 3' })
            if ($i -gt 0) { foreach ($l in $lines[[Math]::Max(0, $i - 12)..$i]) { Write-Log ("  msi> " + $l.Trim()) } }
        } catch { Write-Log "  (msi-log niet leesbaar: $($_.Exception.Message))" }
        Set-Status "failed" "Installeren mislukt (code $code). Installeer de nieuwe versie handmatig of vraag ICT."
    }
} catch {
    Write-Log "install mislukt: $($_.Exception.Message)"
    Set-Status "failed" "Installeren mislukt: $($_.Exception.Message)"
} finally {
    Remove-Item $tmp -ErrorAction SilentlyContinue
}

# --- App weer starten (ook na een mislukte poging: we hebben ze hierboven gestopt) ----------------
# We draaien als SYSTEM en kunnen niet rechtstreeks in de sessie van de gebruiker starten, dus via een
# eenmalige taak voor de groep Gebruikers.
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
