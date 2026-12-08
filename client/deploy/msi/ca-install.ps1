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
$driver     = "Microsoft PS Class Driver"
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
        if (-not (Get-PrinterDriver -Name $driver -ErrorAction SilentlyContinue)) { Add-PrinterDriver -Name $driver }
        if (-not (Get-PrinterPort   -Name $portName -ErrorAction SilentlyContinue)) { Add-PrinterPort -Name $portName -PrinterHostAddress "127.0.0.1" -PortNumber $port }
        if (Get-Printer -Name $printer -ErrorAction SilentlyContinue) {
            Set-Printer -Name $printer -PortName $portName -DriverName $driver
        } else {
            Add-Printer -Name $printer -DriverName $driver -PortName $portName
        }
        Write-InstallLog "printer $printer ok (poort $portName)"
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
        $trigDaily = New-ScheduledTaskTrigger -Daily -At 1:00PM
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
