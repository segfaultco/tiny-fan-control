# Benchmarks

`tfcperf` runs process-level performance scenarios against the real app code, prints `key=value` results and exits. Run it
without arguments for every scenario, its options and its healthy result. Hardware scenarios only read sensors, and fan
speeds are written only to simulated fans; no scenario touches the user's saved state.

```powershell
dotnet build src\TinyFanControl.Perf -c Release
$tfcperf = 'src\TinyFanControl.Perf\bin\Release\net11.0-windows\tfcperf.exe'
$service = 'src\TinyFanControl.Service\bin\Release\net11.0\TinyFanControl.Service.exe'
$app = 'src\TinyFanControl.WinUI3\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\TinyFanControl.WinUI3.exe'

& $tfcperf idle-tick --warmup-s 60 --seconds 60
& $tfcperf service --exe $service --watched
& $tfcperf app --service $service --exe $app --tray
& $tfcperf gui --exe $app --seconds 20 -- --demo
```

It exits 0 when the scenario ran, however bad the result, 1 when it could not measure, and 2 on bad usage.

## Verification loop

`tfcperf verify` publishes the service and app with the MSI's settings (Release, self-contained win-x64, Native AOT).
It needs Visual Studio's C++ build tools. It runs the tests and scenarios and compares the medians with this machine's
baseline in `.issue/measurements/baselines/native-aot/`. Allow about 45 minutes plus publishing time. Close
the app and stop the service first, stay signed in, and leave the machine alone: the app's window opens for a few minutes
of it. Run it elevated to measure what users get, since the service runs as SYSTEM and real hardware then shows more
sensors; `idle-tick` only compares with a baseline measured at the same elevation.

```sh
dotnet run --project src/TinyFanControl.Perf -c Release -- verify

# Development build, using the original JIT baselines in .issue/measurements/baselines/.
dotnet run --project src/TinyFanControl.Perf -c Release -- verify --jit

# Shorter, to see that it runs. CPU and memory only compare with a baseline measured for as long.
dotnet run --project src/TinyFanControl.Perf -c Release -- verify --runs 1 --warmup-s 15 --seconds 10

# Set this machine's baseline, on a clean checkout, then commit the file it writes.
dotnet run --project src/TinyFanControl.Perf -c Release -- verify --label baseline --update-baseline
```

| In the results | What runs |
|---|---|
| `service`, `service-watched` | The service alone; the same, polled as the app does |
| `tray` | The service, and the app in the tray, which doesn't poll |
| `full-app` | The service, and the app with its window open, polling every 2 s |
| `closed`, `window-cycles` | The service, and the app after its window was opened and closed; its growth per open and close |
| `idle-tick` | Reading this machine's real hardware inside the JIT harness |
| `sim-tick`, `sim-tick-watched` | Tick allocations on simulated hardware inside the JIT harness |

The result's `mode` (`native-aot` or `jit`) describes only the service and app processes. The last two rows always
measure JIT code. The harness and tests also run on the JIT in both modes.

`verify --result <result.json>` repeats just the comparison using the saved mode. Older files without a mode count
as JIT. Even an explicit `--baseline <file.json>` must match the result's mode before comparison or replacement.
The first Native AOT run can report no baseline. Use `--update-baseline` on a clean result to establish one.
After building the Release harness, run `pwsh -File src/TinyFanControl.Perf/Test-VerifyModes.ps1` to check these
rules with saved results only.

It exits 1 when the build or a test fails, a scenario can't measure, or a metric is worse than the baseline by more than
its tolerance (`Tolerances` in `Verify.cs`). A machine without a baseline compares only the allocations on simulated
hardware, with another machine's. Each run leaves its `result.json`, `summary.md` and test reports in
`artifacts/verify/`.

Two checks it leaves to you:

```powershell
# The tests that read this machine's real sensors. Read-only.
$env:TINYFANCONTROL_HARDWARE_TESTS = 1
dotnet test --project src\TinyFanControl.Hardware.Tests

# A live service's meter and runtime counters. An installed service needs an elevated shell.
dnx dotnet-counters monitor -n TinyFanControl.Service --counters TinyFanControl,System.Runtime
```

## Comparing two builds

`Compare-Perf.ps1` builds this checkout's harness against each side's `src/` and compares them with
[Strobe](https://github.com/anomalyco/strobe), run through Bun or mise. The base is a git ref or a folder, the head this
checkout. The base must have the same hardware backend API and names, so not one from before the rename to
TinyFanControl.

```powershell
# A sanity check: one cold run per side, not a verdict.
.\src\TinyFanControl.Perf\Compare-Perf.ps1 -Base origin/main -Scenario 'ticks'

# Numbers to quote: interleaved paired runs, with a confidence interval.
.\src\TinyFanControl.Perf\Compare-Perf.ps1 -Base origin/main -Scenario 'idle-tick --warmup-s 30 --seconds 30' -Paired
```

Strobe times the whole process, most of which is startup and fixed waits: the scenario's own value usually moves much
more, so report both. Avoid quotes in a command: they run it through `cmd.exe`, whose `conhost` fails the run with
`RunIncomplete`.

## Reading results

- **What compares:** `verify` shows the current value and a skip reason when it can't compare a metric. Skipped
  metrics don't count as regressions. Both `sim-tick` allocation counts still compare across machines and power plans.
  Other metrics need the same CPU, logical processor count, benchmark ID and active Windows power scheme. Timed
  scenarios also need the same warm-up and measurement window. Neither duration affects `sim-tick`,
  `sim-tick-watched` or `window-cycles`. Only `idle-tick` needs the same elevation.
- **Older baselines:** a missing benchmark ID leaves only the simulated allocations comparable. Remeasure to restore
  the other checks. On first measurement, `verify` saves a random ID in
  `%LOCALAPPDATA%\TinyFanControl\Perf\benchmark-id`. Checkouts under the same local Windows profile share it.
  Changing profiles or deleting the file requires a new baseline. Results record that random ID and the power
  scheme GUID, avoiding computer and account names, hardware serial numbers and custom plan names.
- **CPU per tick:** compare `cpu_mcycles_per_tick`, which is exact. `cpu_ms_per_tick` moves in 15.6 ms steps. `tfcperf`
  and the development builds it starts run without tiered JIT, whose background compiling was most of the per-tick number.
  `jit_methods` above 0 means the window still paid for compiling.
- **Wakeups** count context switches. A thread started and ended within a tick is missed; its cycles are not.
- **Laptop dGPU:** a query that wakes a sleeping NVIDIA GPU costs hundreds of ms, so keep `--spacing-ms` at the service's
  2000 when that is what you measure. Opening LibreHardwareMonitor wakes it too: `dgpu_off=0` means it hadn't gone back
  to sleep by the end, and a longer warm-up helps. Unelevated, `idle-tick` may put its curve on the GPU: see
  `curve_sensor`.
- **`service`** refuses to run beside another service. Close the app too, or it polls the measured one.
- **`service --watched`** measures the service alone. It uses the app's `PipeDaemonClient` from warm-up through the
  last poll, reusing the pipe while the service keeps it open. The delay after each reply (2000 ms by default)
  carries over from warm-up. Older `service-watched` baselines opened a pipe for every poll. `verify` reports
  `polling changed` for that comparison. Remeasure both versions with the same harness.
- **`gui`** refuses to run beside an open app unless you pass `--kill-existing`. Don't set `--settle-ms` to 0 with
  `--minimize`: WinUI crashes (`0xC000027B`) when a window with a `TitleBar` is minimized before its first layout.
