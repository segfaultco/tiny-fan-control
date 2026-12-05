param(
    [Parameter(Mandatory = $true)]
    [string] $InstallFolder,

    [Parameter(Mandatory = $true)]
    [string] $TaskName
)

$ErrorActionPreference = 'Stop'

$daemonPath = Join-Path $InstallFolder 'FanControl.Service.exe'
if (-not (Test-Path -LiteralPath $daemonPath)) {
    throw "Daemon executable was not found at '$daemonPath'."
}

$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute $daemonPath -WorkingDirectory $InstallFolder
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $identity
$principal = New-ScheduledTaskPrincipal -UserId $identity -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -MultipleInstances IgnoreNew `
    -ExecutionTimeLimit (New-TimeSpan -Seconds 0)

Register-ScheduledTask `
    -TaskName $TaskName `
    -Action $action `
    -Trigger $trigger `
    -Principal $principal `
    -Settings $settings `
    -Description 'Starts the Fan Control daemon for the installing user at login.' `
    -Force | Out-Null

Start-ScheduledTask -TaskName $TaskName
