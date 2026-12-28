<#
.SYNOPSIS
    Reads one Windows Energy Meter channel before and after a fixed window.
.EXAMPLE
    .\Measure-Energy.ps1 -List
.EXAMPLE
    .\Measure-Energy.ps1 -Meter RAPL_Package0_PKG -Seconds 300
#>
[CmdletBinding(DefaultParameterSetName = 'Measure')]
param(
    [Parameter(Mandatory, ParameterSetName = 'List')] [switch] $List,
    [Parameter(Mandatory, ParameterSetName = 'Measure')] [string] $Meter,
    [Parameter(ParameterSetName = 'Measure')] [ValidateRange(1, 86400)] [int] $Seconds = 300
)

$ErrorActionPreference = 'Stop'

function Get-EnergyChannel {
    # The CIM class name works across Windows display languages. _Total can double-count overlapping domains.
    $channels = @(Get-CimInstance -ClassName Win32_PerfRawData_PowerMeterCounter_EnergyMeter |
        Where-Object { $_.Name -and $_.Name -ne '_Total' })
    if (!$channels.Count) { throw 'Windows exposes no Energy Meter channels on this machine.' }
    if ($List) { return $channels.Name }

    $match = @($channels | Where-Object Name -eq $Meter)
    if ($match.Count -ne 1) { throw "Cannot identify a unique energy meter '$Meter'. Use -List." }
    if ($null -eq $match[0].Time -or $null -eq $match[0].Energy) { throw 'Missing energy or meter time.' }
    return $match[0]
}

if ($List) {
    Get-EnergyChannel
    return
}

$start = Get-EnergyChannel
Start-Sleep -Seconds $Seconds
$end = Get-EnergyChannel

# Windows reports cumulative picowatt-hours and meter operating time in milliseconds.
$elapsed = ([decimal]$end.Time - [decimal]$start.Time) / 1000
$energy = ([decimal]$end.Energy - [decimal]$start.Energy) / 1000000000000
if ($elapsed -le 0 -or [math]::Abs($elapsed - $Seconds) -gt [math]::Max(1.0, $Seconds * 0.05)) {
    throw 'Meter time did not advance with the measurement window.'
}
if ($energy -le 0) { throw 'The energy counter reset or did not advance.' }

"meter=$($start.Name)"
"elapsed_s=$elapsed"
"meter_energy_wh=$energy"
"meter_average_w=$([math]::Round($energy * 3600 / $elapsed, 4))"
