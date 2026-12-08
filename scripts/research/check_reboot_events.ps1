# Deep investigation of what occurred in a time window (around 13:22 on 2026-11-03 unless a window is given)
param(
    [datetime]$StartTime = '2026-11-03 13:20:00',
    [datetime]$EndTime = '2026-11-03 13:26:00'
)
$ErrorActionPreference = "Continue"

$window = "$($StartTime.ToString('yyyy-MM-dd HH:mm')) - $($EndTime.ToString('yyyy-MM-dd HH:mm'))"
Write-Host "=== 1. SYSTEM EVENT LOGS $window ===" -ForegroundColor Cyan
Get-WinEvent -FilterHashtable @{LogName='System'; StartTime=$StartTime; EndTime=$EndTime} | Select-Object TimeCreated, Id, ProviderName, Message | Format-List

Write-Host "`n=== 2. APPLICATION EVENT LOGS $window ===" -ForegroundColor Cyan
Get-WinEvent -FilterHashtable @{LogName='Application'; StartTime=$StartTime; EndTime=$EndTime} | Select-Object TimeCreated, Id, ProviderName, Message | Format-List
