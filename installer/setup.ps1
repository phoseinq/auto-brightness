# Run by the installer (elevated) after the files are copied into Program Files\AutoBrightness:
#   ProgramData\AutoBrightness : learned points, status, logs (users: read only); cmd\ (users: modify, the app's
#                                only way to talk to the engine, which checks every value)
#   the AutoBrightness service : starts the engine as SYSTEM in the console session (the sign-in screen too)
#   a logon task               : starts the tray app for the user who installed (Settings > Start with Windows)
param([Parameter(Mandatory)] [string]$User)
$ErrorActionPreference = 'Stop'
$prog = $PSScriptRoot
$data = Join-Path $env:ProgramData 'AutoBrightness'

New-Item -ItemType Directory -Force "$data\cmd" | Out-Null
icacls $data /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
icacls "$data\cmd" /grant '*S-1-5-32-545:(OI)(CI)M' | Out-Null

if (-not (Get-Service AutoBrightness -ErrorAction SilentlyContinue)) {
    New-Service -Name AutoBrightness -DisplayName 'Auto Brightness (VEML7700)' -StartupType Automatic `
        -BinaryPathName "`"$prog\AutoBrightnessService.exe`"" `
        -Description 'Monitor brightness from the VEML7700 light sensor and the Fn keys, also on the sign-in screen.' | Out-Null
}
sc.exe failure AutoBrightness reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
Start-Service AutoBrightness

# kept as it is on an update: the user may have turned "Start with Windows" off
$task = 'Auto brightness (VEML7700)'
if (-not (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue)) {
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $User
    $trigger.Delay = 'PT10S'
    Register-ScheduledTask -TaskName $task -Trigger $trigger `
        -Action (New-ScheduledTaskAction -Execute "$prog\ui\AutoBrightness.exe" -Argument '--tray') `
        -Principal (New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Limited) `
        -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit 0) | Out-Null
}
