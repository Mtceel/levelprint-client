<#
  Deferred custom action for the MSI (runs as SYSTEM after the files are copied). Reads its settings
  from HKLM\SOFTWARE\LevelPrint (written natively by the MSI from its properties), writes appsettings.json
  and creates the virtual printer + RAW TCP/IP port. No parameters, so no fragile MSI marshaling.
#>
$ErrorActionPreference = "Stop"
$reg = "HKLM:\SOFTWARE\LevelPrint"
$cfg = Get-ItemProperty -Path $reg

$installDir = $cfg.InstallDir
$port       = [int]$cfg.ListenPort
$printer    = $cfg.PrinterName
# Windows' own colour PostScript driver (signed, colour + A3). The black-and-white "Microsoft PS Class
# Driver" (used up to v0.16) only when the colour driver is missing on this Windows.
$driver     = "MS Publisher Color Printer"
$fallback   = "Microsoft PS Class Driver"
$portName   = "LevelPrint_$port"

# appsettings.json naast de exe
$settings = [ordered]@{
    ServerBaseUrl        = [string]$cfg.ServerBaseUrl
    TenantId             = [string]$cfg.TenantId
    ClientId             = [string]$cfg.ClientId
    ApiScope             = [string]$cfg.ApiScope
    ListenPort           = $port
    StatusRefreshSeconds = 300
    QueueRetrySeconds    = 60
}
$settings | ConvertTo-Json | Set-Content -Path (Join-Path $installDir "appsettings.json") -Encoding UTF8

# driver + RAW-poort + printer (idempotent). Not fatal: a spooler hiccup must not fail the whole
# (silent) update with 1603; the app shows "Printer ontbreekt" with an "Instellen" button instead.
$logDir = Join-Path $env:ProgramData "LevelPrint"
try { New-Item -ItemType Directory -Force -Path $logDir | Out-Null } catch {}
function Write-InstallLog($m) { try { "$(Get-Date -Format s)  $m" | Add-Content -Path (Join-Path $logDir "install.log") } catch {} }
for ($try = 1; $try -le 3; $try++) {
    try {
        if (-not (Get-PrinterDriver -Name $driver -ErrorAction SilentlyContinue)) {
            try { Add-PrinterDriver -Name $driver }
            catch {
                Write-InstallLog "kleurendriver niet beschikbaar ($($_.Exception.Message)), terugval op $fallback"
                $driver = $fallback
                if (-not (Get-PrinterDriver -Name $driver -ErrorAction SilentlyContinue)) { Add-PrinterDriver -Name $driver }
            }
        }
        if (-not (Get-PrinterPort   -Name $portName -ErrorAction SilentlyContinue)) { Add-PrinterPort -Name $portName -PrinterHostAddress "127.0.0.1" -PortNumber $port }
        if (Get-Printer -Name $printer -ErrorAction SilentlyContinue) {
            Set-Printer -Name $printer -PortName $portName -DriverName $driver
        } else {
            Add-Printer -Name $printer -DriverName $driver -PortName $portName
        }
        # A4 + colour as defaults (the colour driver starts on Letter). Not fatal.
        try { Set-PrintConfiguration -PrinterName $printer -PaperSize A4 -Color $true } catch { Write-InstallLog "standaardinstellingen: $($_.Exception.Message)" }
        Write-InstallLog "printer $printer ok (driver $driver, poort $portName)"
        break
    } catch {
        Write-InstallLog "printer instellen poging ${try} mislukt: $($_.Exception.Message)"
        Start-Sleep -Seconds 3
    }
}

# Geplande SYSTEM-taak voor automatische updates (dagelijks + bij opstarten, geen UAC).
$taskName  = "LevelPrint Client Update"
$updScript = Join-Path $installDir "update-check.ps1"
if (Test-Path $updScript) {
    try {
        $action    = New-ScheduledTaskAction -Execute "powershell.exe" `
                        -Argument "-ExecutionPolicy Bypass -NoProfile -WindowStyle Hidden -File `"$updScript`""
        $trigStart = New-ScheduledTaskTrigger -AtStartup
        # Every 30 minutes (only reads version.json; downloads only when there is a newer version).
        # The running app updates even faster: the heartbeat tells it about a new version within a minute.
        # RandomDelay: not every laptop at :00 and :30 sharp.
        $trigDaily = New-ScheduledTaskTrigger -Once -At (Get-Date).Date -RepetitionInterval (New-TimeSpan -Minutes 30) -RandomDelay (New-TimeSpan -Minutes 25)
        $principal = New-ScheduledTaskPrincipal -UserId "NT AUTHORITY\SYSTEM" -LogonType ServiceAccount -RunLevel Highest
        $settings  = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
        Register-ScheduledTask -TaskName $taskName -Action $action -Trigger @($trigStart, $trigDaily) `
                        -Principal $principal -Settings $settings -Force | Out-Null

        # "Zoek naar updates" in the app: let signed-in users START this task (read + execute only;
        # they can't change what it runs, and update-check.ps1 still verifies hash + signature).
        try {
            $svc = New-Object -ComObject Schedule.Service
            $svc.Connect()
            $task = $svc.GetFolder("\").GetTask($taskName)
            $sd = $task.GetSecurityDescriptor(4)            # DACL only
            # Windows stores GRGX as 0x1200a9; check both forms so a reinstall doesn't add duplicates.
            if ($sd -notmatch '\(A;;(GRGX|0x1200a9);;;AU\)') { $task.SetSecurityDescriptor($sd + "(A;;GRGX;;;AU)", 0) }
        } catch { }
    } catch { }
}
