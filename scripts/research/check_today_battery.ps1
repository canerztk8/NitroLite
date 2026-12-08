# Check the battery history of one day in battery-report.html (today, unless -Date is given)
param(
    [ValidatePattern('^\d{4}-\d{2}-\d{2}$')][string]$Date = (Get-Date -Format 'yyyy-MM-dd'),
    [string]$Report = '.\battery-report.html'
)
$ErrorActionPreference = "Continue"

# Without this check a missing report left $html empty and the count below described nothing.
if (-not (Test-Path $Report)) {
    Write-Host "Battery report not found: $Report (run powercfg /batteryreport /output .\battery-report.html first, or pass -Report)." -ForegroundColor Red
    exit 1
}
$html = Get-Content $Report -Raw
# Search for all occurrences of the day's entries in the battery report
$rows = [regex]::Matches($html, [regex]::Escape($Date) + ".*?</tr>", [System.Text.RegularExpressions.RegexOptions]::Singleline)
Write-Host "Found $($rows.Count) matches for ${Date}:"
foreach ($m in $rows) {
    $cleaned = ($m.Value -replace "<.*?>", " ") -replace "\s+", " "
    Write-Host $cleaned.Trim()
}
