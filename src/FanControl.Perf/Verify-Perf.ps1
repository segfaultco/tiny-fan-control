<#
.SYNOPSIS
    The verification loop: builds, tests and measures this checkout, then compares it with a baseline.

.DESCRIPTION
    Runs every test and the fcperf scenarios that measure what recurs: the simulated machine's ticks, the service, and
    idle-tick, which reads this machine's real sensors (read-only). Keeps each metric's median over -Runs runs.
    Exits 1 when the build or a test fails, when a scenario can't measure, or when a metric regressed.

    Real hardware shows more when elevated, so idle-tick only compares with a baseline measured at the same elevation.

    Outputs go to artifacts/verify/ (git-ignored). Works in Windows PowerShell 5.1 and PowerShell 7.

.EXAMPLE
    .\src\FanControl.Perf\Verify-Perf.ps1

.EXAMPLE
    # Make the current commit the baseline.
    .\src\FanControl.Perf\Verify-Perf.ps1 -Label baseline -UpdateBaseline

.EXAMPLE
    # Compare two earlier results, without measuring.
    .\src\FanControl.Perf\Verify-Perf.ps1 -Result after\result.json -Baseline before\result.json
#>
[CmdletBinding()]
param(
    [ValidatePattern('^[\w.-]+$')] [string] $Label = 'local',
    [ValidateRange(1, 99)] [int] $Runs = 3,
    [int] $WarmupSeconds = 60,
    [int] $WindowSeconds = 60,
    [string] $Baseline,
    [switch] $UpdateBaseline,
    [string] $Result
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $Baseline) { $Baseline = Join-Path $repo '.issue\measurements\baseline.json' }

# How far above the baseline a metric may go: the larger of an amount and a percentage. Other metrics never fail.
$tolerances = @{
    alloc_bytes_per_tick = @{ Amount = 8; Percent = 0 }
    cpu_mcycles_per_tick = @{ Amount = 0; Percent = 20 }
    wakeups_per_tick     = @{ Amount = 0.5; Percent = 20 }
    hw_updates_per_tick  = @{ Amount = 0.1; Percent = 0 }
    private_mb           = @{ Amount = 2; Percent = 5 }
    threads              = @{ Amount = 2; Percent = 0 }
    handles              = @{ Amount = 20; Percent = 0 }
}

$window = '--warmup-s', $WarmupSeconds, '--seconds', $WindowSeconds
$service = @('service', '--exe', 'src\FanControl.Service\bin\Release\net11.0\FanControl.Service.exe') + $window
$scenarios = [ordered]@{
    'sim-tick'         = @('sim-tick')
    'sim-tick-watched' = 'sim-tick', '--watched'
    'service'          = $service
    'service-watched'  = $service + '--watched'
    'idle-tick'        = @('idle-tick') + $window
}

# Metrics that depend on what this machine's hardware shows, which depends on elevation too.
$realHardware = 'idle-tick.'

# String interpolation ignores the user's culture. -f and ToString() don't.
$invariant = [cultureinfo]::InvariantCulture

function Invoke-Checked([string] $what, [scriptblock] $block) {
    & $block
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit $LASTEXITCODE)." }
}

# Exact, so that a metric at its limit passes. A cast isn't: PowerShell 7 goes through a double.
function ConvertTo-Decimal($number) { [decimal]::Parse("$number", $invariant) }

function Get-Median([decimal[]] $values) {
    $sorted = @($values | Sort-Object)
    $middle = ($sorted.Length - 1) / 2
    ($sorted[[Math]::Floor($middle)] + $sorted[[Math]::Ceiling($middle)]) / 2
}

# ConvertTo-Json writes differently in 5.1 and 7, and a committed baseline should diff well.
function Format-Json($value, [string] $indent = '') {
    if ($value -is [Collections.IDictionary]) {
        $members = foreach ($key in $value.Keys) { "$indent  ""$key"": $(Format-Json $value[$key] "$indent  ")" }
        "{`n$($members -join ",`n")`n$indent}"
    } elseif ($value -is [string]) {
        '"' + ($value -replace '(["\\])', '\$1') + '"'
    } else {
        "$value".ToLowerInvariant()
    }
}

function Read-Json([string] $path) { Get-Content -Raw -Encoding UTF8 $path | ConvertFrom-Json }

$dirty = if ($Result) { (Read-Json $Result).dirty } else { [bool](git -C $repo status --porcelain) }
if ($UpdateBaseline -and $dirty) { throw 'A baseline must come from a commit: this checkout, or the result, has uncommitted changes.' }

if (-not $Result) {
    $run = Join-Path $repo "artifacts\verify\$([DateTime]::Now.ToString('yyyyMMdd-HHmmss', $invariant))-$Label"
    New-Item -ItemType Directory -Force $run | Out-Null

    $dotnetRoot = $env:DOTNET_ROOT
    Push-Location $repo # dotnet looks for global.json here.
    try {
        foreach ($project in 'src\FanControl.Service', 'src\FanControl.Perf') {
            Write-Host "== building $project"
            Invoke-Checked "$project build" { dotnet build $project -c Release -v:quiet -nologo }
        }

        # The SDK that built them may not be the machine's, which is where their exes look for .NET.
        $sdk = (dotnet msbuild src\FanControl.Perf -getProperty:NetCoreRoot -getProperty:BundledNETCoreAppPackageVersion | ConvertFrom-Json).Properties
        $env:DOTNET_ROOT = $sdk.NetCoreRoot

        $measured = [ordered]@{
            label   = $Label
            commit  = git rev-parse HEAD
            dirty   = $dirty
            date    = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', $invariant)
            machine = [ordered]@{
                cpu       = "$((Get-CimInstance Win32_Processor).Name)".Trim()
                cores     = [Environment]::ProcessorCount
                osBuild   = [Environment]::OSVersion.Version.Build
                dotnet    = $sdk.BundledNETCoreAppPackageVersion
                powerPlan = "$(powercfg /getactivescheme)" -replace '.*\((.*)\).*', '$1'
                elevated  = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
            }
            runs    = [ordered]@{ count = $Runs; warmupSeconds = $WarmupSeconds; windowSeconds = $WindowSeconds }
            tests   = [ordered]@{ passed = 0; skipped = 0 }
            metrics = [ordered]@{}
        }

        foreach ($project in Get-ChildItem src -Recurse -Filter *.Tests.csproj) {
            Write-Host "== testing $($project.BaseName)"
            Invoke-Checked $project.BaseName {
                dotnet test --project $project.FullName -c Release --results-directory $run --report-xunit-trx --report-xunit-trx-filename "$($project.BaseName).trx"
            }

            $counters = ([xml](Get-Content -Raw -Encoding UTF8 "$run\$($project.BaseName).trx")).TestRun.ResultSummary.Counters
            $measured.tests.passed += [int]$counters.passed
            $measured.tests.skipped += [int]$counters.notExecuted
        }

        $samples = [ordered]@{}
        for ($i = 1; $i -le $Runs; $i++) {
            foreach ($scenario in $scenarios.Keys) {
                Write-Host "== $scenario ($i/$Runs)"
                Invoke-Checked $scenario { & src\FanControl.Perf\bin\Release\net11.0-windows\fcperf.exe $scenarios[$scenario] } | ForEach-Object {
                    Write-Host $_
                    $metric, $value = $_ -split '='
                    # Text, such as the sensor a curve follows, is only shown.
                    $number = [decimal]0
                    if ([decimal]::TryParse($value, [Globalization.NumberStyles]::Float, $invariant, [ref]$number)) { $samples["$scenario.$metric"] += @($number) }
                }
            }
        }

        foreach ($metric in $samples.Keys) { $measured.metrics[$metric] = Get-Median $samples[$metric] }

        $Result = Join-Path $run 'result.json'
        [IO.File]::WriteAllText($Result, "$(Format-Json $measured)`n") # Set-Content would write a BOM in 5.1.
    } finally {
        Pop-Location
        $env:DOTNET_ROOT = $dotnetRoot
    }
}

$now = Read-Json $Result
$base = if (Test-Path $Baseline) { Read-Json $Baseline }
$otherMachine = $base -and $base.machine.cpu -ne $now.machine.cpu
$otherElevation = $base -and [bool]$base.machine.elevated -ne [bool]$now.machine.elevated

$regressions = 0
$rows = foreach ($metric in $now.metrics.PSObject.Properties) {
    $name = $metric.Name
    $kind = $name.Split('.')[-1]
    if ($otherMachine -and $kind -ne 'alloc_bytes_per_tick') { continue }
    if ($otherElevation -and $name.StartsWith($realHardware)) { continue }

    $value = ConvertTo-Decimal $metric.Value
    if ($null -eq $base.metrics.$name) {
        "| $name | | $value | | |"
        continue
    }

    $before = ConvertTo-Decimal $base.metrics.$name
    $change = $value - $before
    $verdict = ''
    if ($tolerances.ContainsKey($kind)) {
        $allowed = [Math]::Max([decimal]$tolerances[$kind].Amount, $before * $tolerances[$kind].Percent / 100)
        $verdict = if ($change -gt $allowed) { '**regressed**' } elseif ($change -lt -$allowed) { 'improved' } else { 'ok' }
        if ($change -gt $allowed) { $regressions++ }
    }

    $changeText = $change.ToString('+0.###;-0.###;0', $invariant)
    if ($before -ne 0) { $changeText += ($change / $before).ToString(' (+0.0%); (-0.0%); (0.0%)', $invariant) }
    "| $name | $before | $value | $changeText | $verdict |"
}

$note = if (-not $base) {
    "There is no baseline to compare with at $Baseline."
} elseif ($otherMachine) {
    "The baseline is from another machine ($($base.machine.cpu)), so only allocations compare."
} else {
    $elevation = if ($base.machine.elevated) { 'elevated' } else { 'unelevated' }
    "The baseline is $($base.label) at $($base.commit)." + $(if ($otherElevation) { " It was measured $elevation, so idle-tick doesn't compare." })
}

$summary = @(
    "# $($now.label) at $($now.commit)$(if ($now.dirty) { ' with uncommitted changes' })"
    ''
    "$note $($now.tests.passed) tests passed, $($now.tests.skipped) skipped."
    ''
    '| Metric | Baseline | Now | Change | Verdict |'
    '|---|---:|---:|---:|---|'
    $rows
) -join "`n"
Write-Host "`n$summary"
[IO.File]::WriteAllText((Join-Path (Split-Path (Resolve-Path $Result)) 'summary.md'), "$summary`n")

if ($UpdateBaseline) {
    New-Item -ItemType Directory -Force (Split-Path $PSCmdlet.GetUnresolvedProviderPathFromPSPath($Baseline)) | Out-Null
    Copy-Item $Result $Baseline
    Write-Host "`nThe baseline is now this result: $Baseline"
}

if ($regressions) {
    Write-Host "`nRegressed metrics: $regressions."
    exit 1
}

exit 0
