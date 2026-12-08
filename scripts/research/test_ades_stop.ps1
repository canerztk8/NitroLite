#requires -RunAsAdministrator
# Controlled empirical test: Stop AcerDeviceEnablingServiceV2 and observe NitroSense
$ErrorActionPreference = "Continue"
$svcName = "AcerDeviceEnablingServiceV2"

# The service is started again at the end whatever happens, so the experiment may only begin from a service
# that was running before it; a service that was stopped stays stopped.
$svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
if (-not $svc) { Write-Host "$svcName is not installed; there is nothing to test." -ForegroundColor Red; exit 1 }
if ($svc.Status -ne "Running") {
    Write-Host "$svcName is $($svc.Status), not Running; the experiment is not started." -ForegroundColor Red
    exit 1
}

# Stop-Service -Force also stops every running service that depends on the service under test, while Start-Service
# starts only the service itself. The dependents are listed here first and started again after it.
$dependents = @($svc.DependentServices | Where-Object { $_.Status -eq "Running" } | ForEach-Object { $_.Name })
Write-Host "=== Running services that depend on $svcName ===" -ForegroundColor Cyan
if ($dependents.Count -eq 0) { Write-Host "NONE" } else { $dependents | ForEach-Object { Write-Host "  $_" } }

Write-Host "`n=== Current NitroSense PID and connection state ===" -ForegroundColor Cyan
$nsProc = Get-Process -Name "NitroSense" -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 -or $_.WorkingSet64 -gt 100MB } | Select-Object -First 1
Write-Host "NitroSense main PID: $($nsProc.Id)"

$connBefore = Get-NetTCPConnection | Where-Object { $_.LocalPort -eq 51779 -or $_.RemotePort -eq 51779 }
Write-Host "Connection before stopping ADESv2:"
$connBefore | Format-Table -AutoSize

try {
    Write-Host "`nStopping AcerDeviceEnablingServiceV2..." -ForegroundColor Yellow
    Stop-Service -Name $svcName -Force
    # Stop-Service fails without stopping anything when it is not allowed to; the status is read back and the
    # experiment is abandoned, instead of the "during" section being written as if the service had stopped.
    $stopped = Get-Service -Name $svcName
    if ($stopped.Status -ne "Stopped") {
        throw "AcerDeviceEnablingServiceV2 is still $($stopped.Status) after Stop-Service; the experiment is abandoned."
    }
    Start-Sleep -Seconds 2

    $connDuring = Get-NetTCPConnection | Where-Object { $_.LocalPort -eq 51779 -or $_.RemotePort -eq 51779 } -ErrorAction SilentlyContinue
    Write-Host "Connection during ADESv2 stopped:"
    $connDuring

    $nsRunning = Get-Process -Name "NitroSense" -ErrorAction SilentlyContinue
    Write-Host "NitroSense process count: $($nsRunning.Count)"
} finally {
    # Runs on the normal path, when the experiment is abandoned and on Ctrl+C.
    Write-Host "`nRestarting AcerDeviceEnablingServiceV2..." -ForegroundColor Green
    Start-Service -Name $svcName
    foreach ($dependent in $dependents) {
        if ((Get-Service -Name $dependent).Status -ne "Running") { Start-Service -Name $dependent }
    }
}
Start-Sleep -Seconds 2

$connAfter = Get-NetTCPConnection | Where-Object { $_.LocalPort -eq 51779 -or $_.RemotePort -eq 51779 } -ErrorAction SilentlyContinue
Write-Host "Connection after restarting ADESv2:"
$connAfter | Format-Table -AutoSize

$svcStatus = Get-Service -Name $svcName
Write-Host "Service final status: $($svcStatus.Status)"
foreach ($dependent in $dependents) {
    Write-Host "Dependent service final status: $dependent $((Get-Service -Name $dependent).Status)"
}
