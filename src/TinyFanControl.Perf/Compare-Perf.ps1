<#
.SYNOPSIS
    Compares one tfcperf scenario between two checkouts with Strobe.

.DESCRIPTION
    Builds this checkout's src/TinyFanControl.Perf twice, once against each side's src/, so both sides run
    the same harness code. Base can be a git ref (checked out into a temporary worktree) or a folder.

    By default it is a quick sanity check: each side runs once directly (to print its key=value results) and
    once under `strobe run --check`. -Paired runs Strobe's full interleaved paired comparison instead.

    Outputs go to artifacts/perf/ (git-ignored). Works in Windows PowerShell 5.1 and PowerShell 7.

.EXAMPLE
    .\src\TinyFanControl.Perf\Compare-Perf.ps1 -Base origin/main -Scenario 'ticks'

.EXAMPLE
    .\src\TinyFanControl.Perf\Compare-Perf.ps1 -Base origin/main -Scenario 'idle-tick --warmup-s 30 --seconds 30' -Paired

.EXAMPLE
    # {root} is replaced by each side's checkout; -BuildApp builds the WinUI app in both first.
    .\src\TinyFanControl.Perf\Compare-Perf.ps1 -Base origin/main -BuildApp -Scenario 'gui --exe {root}\src\TinyFanControl.WinUI3\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\TinyFanControl.WinUI3.exe --seconds 20 -- --demo'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $Base,
    [string] $Head,
    [Parameter(Mandatory = $true)] [string] $Scenario,
    [switch] $Paired,
    [switch] $BuildApp,
    [switch] $KeepWorktree,
    [string] $StrobeVersion = '0.44.1'
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $Head) { $Head = $repo }
$Head = (Resolve-Path $Head).Path
$artifacts = Join-Path $repo 'artifacts\perf'
New-Item -ItemType Directory -Force $artifacts | Out-Null

function Invoke-Checked([string] $what, [scriptblock] $block) {
    & $block
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit $LASTEXITCODE)." }
}

# Base: a folder, or a git ref checked out into a throwaway worktree.
$worktree = $null
if (Test-Path $Base -PathType Container) {
    $baseRoot = (Resolve-Path $Base).Path
} else {
    $worktree = Join-Path $artifacts ('checkout-' + ($Base -replace '[^A-Za-z0-9._-]', '_'))
    if (Test-Path $worktree) { Invoke-Checked 'git worktree remove' { git -C $repo worktree remove --force $worktree } }
    Invoke-Checked 'git worktree add' { git -C $repo worktree add --detach $worktree $Base }
    $baseRoot = $worktree
}

try {
    $sides = [ordered]@{ base = $baseRoot; head = $Head }
    $commands = @{}

    foreach ($side in $sides.Keys) {
        $root = $sides[$side]

        if ($BuildApp) {
            Write-Host "== building the WinUI app ($side)"
            Invoke-Checked "WinUI build ($side)" {
                dotnet build (Join-Path $root 'src\TinyFanControl.WinUI3\TinyFanControl.WinUI3.csproj') -c Release -p:Platform=x64 -v:quiet -nologo
            }
        }

        # A private copy of the harness per side, so the two builds never share obj/ folders.
        $harness = Join-Path $artifacts "harness-$side"
        if (Test-Path $harness) { Remove-Item -Recurse -Force $harness }
        Copy-Item -Recurse (Join-Path $repo 'src\TinyFanControl.Perf') $harness
        foreach ($leftover in 'bin', 'obj') {
            $path = Join-Path $harness $leftover
            if (Test-Path $path) { Remove-Item -Recurse -Force $path }
        }

        $out = Join-Path $artifacts $side
        Write-Host "== building tfcperf against $root ($side)"
        Invoke-Checked "tfcperf build ($side)" {
            dotnet build (Join-Path $harness 'TinyFanControl.Perf.csproj') -c Release "-p:RepoRoot=$root" -o $out -v:quiet -nologo
        }

        $exe = Join-Path $out 'tfcperf.exe'
        $commands[$side] = "$exe $($Scenario.Replace('{root}', $root))"
        if ($commands[$side] -match '"') { Write-Warning 'Quotes make Strobe run the command through cmd.exe; prefer paths without spaces.' }
    }

    if (-not $Paired) {
        foreach ($side in $sides.Keys) {
            Write-Host "== $side (direct run)"
            $parts = $commands[$side].Split(' ', [StringSplitOptions]::RemoveEmptyEntries)
            Invoke-Checked "tfcperf ($side)" { & $parts[0] $parts[1..($parts.Length - 1)] }
        }
    }

    # Strobe through Bun: bunx if it is on PATH, else mise (user-scope install, no admin).
    $strobeArgs = @('run')
    if (-not $Paired) { $strobeArgs += '--check' }
    $strobeArgs += @('--base', $commands['base'], '--head', $commands['head'])

    Write-Host "== strobe $($strobeArgs -join ' ')"
    $strobeDir = Join-Path $artifacts 'strobe'
    New-Item -ItemType Directory -Force $strobeDir | Out-Null
    Push-Location $strobeDir
    try {
        # A mise shim can exist without a configured version, so check that bunx actually runs.
        $haveBunx = $false
        if (Get-Command bunx -ErrorAction SilentlyContinue) {
            try {
                $null = & bunx --version 2>&1
                $haveBunx = $LASTEXITCODE -eq 0
            } catch {
                # Windows PowerShell turns a native command's stderr into an error under 'Stop'.
            }
        }

        Invoke-Checked 'Strobe' {
            if ($haveBunx) {
                & bunx "@hona/strobe@$StrobeVersion" @strobeArgs
            } else {
                & mise exec bun@latest -- bunx "@hona/strobe@$StrobeVersion" @strobeArgs
            }
        }
    } finally {
        Pop-Location
    }
} finally {
    if ($worktree -and -not $KeepWorktree) { git -C $repo worktree remove --force $worktree | Out-Null }
}
