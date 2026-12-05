param(
    [Parameter(Mandatory = $true)]
    [string] $TaskName
)

$ErrorActionPreference = 'SilentlyContinue'

Stop-ScheduledTask -TaskName $TaskName
Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
