# Only recompare saved results. Give the harness its own checkout so baseline updates stay in the temp folder.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = [System.IO.Directory]::CreateTempSubdirectory('tfcperf-modes-').FullName

function Test-Comparison([string]$Result, [int]$ExitCode, [string]$Expected, [string[]]$Options = @()) {
    $output = dotnet "$root/bin/tfcperf.dll" verify --result "$root/$Result.json" @Options 2>&1 | Out-String
    if ($LASTEXITCODE -ne $ExitCode -or !$output.Contains($Expected)) {
        throw "Expected exit $ExitCode and '$Expected' for $Result $Options. Got $LASTEXITCODE and $output"
    }
}

try {
    Copy-Item "$PSScriptRoot/bin/Release/net11.0-windows" "$root/bin" -Recurse
    New-Item "$root/TinyFanControl.slnx" -ItemType File | Out-Null
    $baselines = "$root/.issue/measurements/baselines"
    $sample = Get-ChildItem "$PSScriptRoot/../../.issue/measurements/baselines/*.json" | Select-Object -First 1
    $result = Get-Content $sample.FullName -Raw | ConvertFrom-Json -AsHashtable
    $result.machine.cpu = 'Test CPU'
    $result.Remove('mode')
    $result | ConvertTo-Json | Set-Content "$root/legacy.json"
    foreach ($mode in 'jit', 'native-aot', 'unknown') {
        $result.mode = $mode
        $result | ConvertTo-Json | Set-Content "$root/$mode.json"
    }

    Test-Comparison legacy 0 'jit mode' @('--update-baseline')
    Test-Comparison native-aot 0 'There is no baseline' @('--update-baseline')
    Test-Comparison native-aot 0 'run inside tfcperf on the JIT'
    Test-Comparison native-aot 2 "--jit doesn't match" @('--jit')
    Test-Comparison jit 0 'The baseline is' @('--baseline', "$baselines/test-cpu.json")
    Test-Comparison native-aot 0 'native-aot mode' @('--baseline', "$baselines/native-aot/test-cpu.json")
    Test-Comparison native-aot 2 'Cannot compare' @('--baseline', "$baselines/test-cpu.json", '--update-baseline')
    Test-Comparison legacy 2 'Cannot compare' @('--baseline', "$baselines/native-aot/test-cpu.json")
    Test-Comparison jit 0 'The baseline is'
    Test-Comparison unknown 2 'Unknown verification mode'
    Write-Output 'Verification mode checks passed.'
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
