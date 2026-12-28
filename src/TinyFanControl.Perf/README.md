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

## Windows Energy Meter on desktops and laptops

Use the built-in Windows Energy Meter performance counters on machines that expose them. No battery,
LibreHardwareMonitor session or service change is needed. List channels first, then choose one by name.

```powershell
.\src\TinyFanControl.Perf\Measure-Energy.ps1 -List
# Example for an Intel CPU package. Use a channel listed on your machine.
.\src\TinyFanControl.Perf\Measure-Energy.ps1 -Meter RAPL_Package0_PKG -Seconds 300
```

The script reads Windows' cumulative energy and meter time twice and sleeps in between. It reports the
difference in watt-hours (`meter_energy_wh`) and average watts (`meter_average_w`) over `elapsed_s`.
Use several minutes for comparisons. Short windows are useful for checking the counter. Missing channels,
stalled or decreasing counters and inconsistent meter time fail the run.

A CPU package channel covers all work on that package, including the observer. RAPL values can be modelled.
Channels may overlap, so avoid summing them or using `_Total`. For whole-desktop input energy use a wall meter.
To estimate the cost of a change, alternate builds on the same machine and channel with matched workload,
warm-up, background activity, power mode and window length. Compare paired differences against run-to-run
variation. Include a repeated unchanged build to measure noise.

For attribution, record a separate [Windows Performance Recorder](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/windows-performance-recorder)
trace and inspect CPU activity by process in Windows Performance Analyzer. Tracing itself adds work.
Windows' [Energy Estimation Engine](https://learn.microsoft.com/en-us/shows/defrag-tools/157-energy-estimation-engine-e3)
also provides historical app estimates through `powercfg /srumutil`. Neither gives a direct per-process meter.

## Whole-machine battery discharge

On a Windows laptop, unplug, let the workload settle, then run `& $tfcperf battery --seconds 900`. This opt-in
scenario runs independently of `verify`. It observes whatever is already running and changes no power settings.

Every 5 s it reads the signed discharge rate in mW from Windows'
[`SYSTEM_BATTERY_STATE`](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-system_battery_state).
It averages adjacent rates over each actual interval and sums the energy. `machine_energy_wh` is the estimated
energy drawn from the battery in watt-hours. `machine_average_w` divides that by elapsed hours. Check `elapsed_s`
and `samples` alongside them. Both figures include the display, fans, other programs and the sampler itself.
They cannot attribute energy to a process.

The minimum is 5 minutes, the default 15. Battery gauges can smooth or repeat readings. Use longer windows
for noisy results. A failed query, missing or changed battery, AC power, charging, unavailable discharge rate
or a sampling gap over 10 s invalidates the run (exit 1, no energy result). Brief changes between samples can
go unseen. Keep the machine awake and unplugged throughout.

Compare runs on the same laptop with the same brightness, power mode, workload, peripherals, background activity,
starting charge range and thermal conditions. Avoid crossing battery saver thresholds. Alternate the two builds
in repeated pairs, allowing the same warm-up each time. Compare average watts and the spread of paired differences.
If the difference is within run-to-run variation, report it as inconclusive.

## Verification loop

`tfcperf verify` builds the service and the app, runs the tests and the scenarios that measure what recurs every tick, and
compares the medians with this machine's baseline in `.issue/measurements/baselines/`. It takes about 45 minutes. Close
the app and stop the service first, stay signed in, and leave the machine alone: the app's window opens for a few minutes
of it. Run it elevated to measure what users get, since the service runs as SYSTEM and real hardware then shows more
sensors; `idle-tick` only compares with a baseline measured at the same elevation.

```sh
dotnet run --project src/TinyFanControl.Perf -c Release -- verify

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
| `idle-tick` | Reading this machine's real hardware, which every row above adds to |
| `sim-tick` | The tick alone, in process: allocations only |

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

- **Compare like with like:** same machine, same power plan, same elevation.
- **CPU per tick:** compare `cpu_mcycles_per_tick`, which is exact. `cpu_ms_per_tick` moves in 15.6 ms steps. `tfcperf`
  and the service it starts run without tiered JIT, whose background compiling was most of the per-tick number.
  `jit_methods` above 0 means the window still paid for compiling.
- **Context switches** retain the historical key `wakeups_per_tick` for baseline compatibility. Threads that exit
  before the final snapshot lose their counts. This counter measures neither CPU sleep exits nor energy.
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
