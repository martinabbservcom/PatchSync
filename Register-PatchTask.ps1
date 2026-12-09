param(
    [Parameter(Mandatory)][string]$ExePath,   # full path to PatchSync.exe
    [string]$At = '19:00'
)
# Registers a daily task on the internet-connected machine. `PatchSync.exe --auto` only downloads
# what is new, so it picks up Patch Tuesday releases and retries daily until they are published.
# Run from an elevated PowerShell.
$exe = (Resolve-Path $ExePath).Path
$action  = New-ScheduledTaskAction -Execute $exe -Argument '--auto' -WorkingDirectory (Split-Path $exe)
$trigger = New-ScheduledTaskTrigger -Daily -At $At
$set     = New-ScheduledTaskSettingsSet -StartWhenAvailable -RunOnlyIfNetworkAvailable
Register-ScheduledTask -TaskName 'PatchSync' -Action $action -Trigger $trigger -Settings $set `
    -User 'SYSTEM' -RunLevel Highest -Force
