<#
  Deferred custom action for the MSI (runs as SYSTEM before the files are removed). Removes the printer
  and its port. Reads settings from HKLM\SOFTWARE\LevelPrint, with sane fallbacks.
#>
$ErrorActionPreference = "Continue"
$cfg = Get-ItemProperty -Path "HKLM:\SOFTWARE\LevelPrint" -ErrorAction SilentlyContinue
$port    = if ($cfg -and $cfg.ListenPort)  { [int]$cfg.ListenPort } else { 9101 }
$printer = if ($cfg -and $cfg.PrinterName) { $cfg.PrinterName }     else { "LevelPrint" }
$portName = "LevelPrint_$port"

Unregister-ScheduledTask -TaskName "LevelPrint Client Update" -Confirm:$false -ErrorAction SilentlyContinue
Get-Process -Name "LevelPrintClient" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
if (Get-Printer     -Name $printer  -ErrorAction SilentlyContinue) { Remove-Printer     -Name $printer  -ErrorAction SilentlyContinue }
if (Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue) { Remove-PrinterPort -Name $portName -ErrorAction SilentlyContinue }
