#requires -RunAsAdministrator
# Removes the "AcerNitroSenseMuxRestore" logon task created by older versions of
# Fix-NitroSense-Service.ps1 / Restore-Mux-Setting.ps1. That task rewrote
# HKLM\SOFTWARE\OEM\AcerAgentService\AdvanceSettings\discrete_gpu_support with highest privileges on every logon.
# The value stays as the task last wrote it; only the task is removed.
# Only the task of that name in the root folder ("\") is looked at, and only when its action runs one of those two
# scripts or writes that value. A task with the same name in another folder is not seen, and a task in the root
# folder with another action is left alone and reported: it is not ours to remove.
# Run from an elevated PowerShell.
$ErrorActionPreference = "Stop"

$taskName = "AcerNitroSenseMuxRestore"
$taskPath = "\"
$task = Get-ScheduledTask -TaskName $taskName -TaskPath $taskPath -ErrorAction SilentlyContinue
if ($null -eq $task) {
    Write-Host "Gorev bulunamadi: $taskPath$taskName (kaldirilacak bir sey yok)." -ForegroundColor Green
    return
}

# The old task ran one of the two scripts (the folder they were in differs per machine, so only the file name is
# matched) or set the value from a command line. Anything else carries the same name by coincidence.
$actionText = ($task.Actions | ForEach-Object { "$($_.Execute) $($_.Arguments)" }) -join "`n"
if ($actionText -notmatch 'Restore-Mux-Setting\.ps1|Fix-NitroSense-Service\.ps1|discrete_gpu_support') {
    throw "Gorev silinmedi: $taskPath$taskName eski Restore-Mux-Setting.ps1 / Fix-NitroSense-Service.ps1 betigini calistirmiyor. Eylemi soyle:`n$actionText"
}

Unregister-ScheduledTask -TaskName $taskName -TaskPath $taskPath -Confirm:$false
if (Get-ScheduledTask -TaskName $taskName -TaskPath $taskPath -ErrorAction SilentlyContinue) {
    throw "Gorev kaldirilamadi: $taskPath$taskName"
}
Write-Host "Gorev kaldirildi: $taskPath$taskName" -ForegroundColor Green
