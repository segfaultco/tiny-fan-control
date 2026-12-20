# Benchmarks

`TinyFanControl.Perf` (`tfcperf.exe`) is a set of process-level performance scenarios. Each run starts, does a fixed
amount of work against the real app code, prints `key=value` results and exits. Because every run is one
process that exits, [Strobe](https://github.com/anomalyco/strobe) can time a base build against a head build,
and the printed values give the scenario-specific numbers that Strobe can't see.

These are not microbenchmarks. They reproduce the Windows behaviours from
[Your app feels awful on Windows](https://lukeparker.dev/your-app-feels-awful-on-windows/): timer granularity,
waking a sleeping dGPU, Defender and indexer file locks, and a busy idle window.

## Scenarios

| Scenario | Measures | Healthy result | Hardware |
|---|---|---|---|
| `ticks` | Share of daemon-style timer ticks whose curve reaches the fan when probe interval == tick period | `curve_applies_pct=100` | none |
| `hw` | Time per tick to update and read every (or every `--filter`-matching) sensor through the LHM backend | lower `tick_ms` | real, read-only |
| `idle-tick` | What recurs on real hardware with no client watching: CPU cycles, wakeups and allocations per 2 s tick of the whole process, LibreHardwareMonitor's own threads included, after a warm-up. One curve on a real sensor (the CPU's if it gives a reading, or `--sensor sim`) drives a simulated fan; `--groups` picks the LHM groups | low `cpu_mcycles_per_tick` and `wakeups_per_tick`, `hw_updates_per_tick=1`, `jit_methods=0`, `dgpu_off=1` | real, read-only |
| `persist` | State saves while another handle holds the file like Defender or the Search indexer (read, no `FILE_SHARE_DELETE`) | `persist_failed=0` | none |
| `unclean-exit` | Whether an attached curve survives an exit without `StopAsync` | `curves_kept=1/1` | none |
| `sim-tick` | Memory a warm tick allocates while driving every kind of fan, with no client or with one (`--watched`) | `alloc_bytes_per_tick=0` (256 with `--watched`), every tick synchronous | simulated |
| `service` | CPU and wakeups per tick, memory, threads and handles of the real service, with no client or with one polling it (`--watched`) | low `cpu_mcycles_per_tick`, `wakeups_per_tick` and `private_mb` | simulated |
| `app` | The same for the app and the service beside it, measured apart: the app in the tray (`--tray`, it doesn't poll), with its window open (polling every 2 s and drawing), or with the window opened and closed (`--closed`: closing hides it). `--cycles N` instead opens and closes the window N times as a person does, launching the app again and posting `WM_CLOSE`, and reports the app's growth per cycle. The app gets a temporary settings folder with a finished setup | low `app.` and `service.` `cpu_mcycles_per_tick` and `wakeups_per_tick`; `private_mb_per_cycle` and `handles_per_cycle` near 0 | simulated |
| `gui` | Idle CPU (ms/s), private memory, threads and handles of the WinUI window | low `idle_cpu_ms_per_s` | none with `-- --demo` |

`tfcperf` with no arguments lists every option. Examples:

```powershell
dotnet build src\TinyFanControl.Perf -c Release
$tfcperf = 'src\TinyFanControl.Perf\bin\Release\net11.0-windows\tfcperf.exe'

& $tfcperf ticks --count 20
& $tfcperf hw --ticks 20 --spacing-ms 300 --filter intelcpu
& $tfcperf idle-tick --warmup-s 60 --seconds 60
& $tfcperf idle-tick --warmup-s 60 --seconds 60 --groups gpu --sensor sim  # the GPU group while nothing reads it
& $tfcperf persist --iterations 10 --hold-ms 300
& $tfcperf unclean-exit
& $tfcperf sim-tick --watched
& $tfcperf service --exe src\TinyFanControl.Service\bin\Release\net11.0\TinyFanControl.Service.exe --watched
& $tfcperf service --exe src\TinyFanControl.Service\bin\Release\net11.0\TinyFanControl.Service.exe --probe-ms 1500,2000  # the curves' intervals, taken in turn; metrics stay per 2 s
& $tfcperf app --service src\TinyFanControl.Service\bin\Release\net11.0\TinyFanControl.Service.exe --exe src\TinyFanControl.WinUI3\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\TinyFanControl.WinUI3.exe --tray
& $tfcperf app --service src\TinyFanControl.Service\bin\Release\net11.0\TinyFanControl.Service.exe --exe src\TinyFanControl.WinUI3\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\TinyFanControl.WinUI3.exe --cycles 20
& $tfcperf gui --exe src\TinyFanControl.WinUI3\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\TinyFanControl.WinUI3.exe --seconds 20 -- --demo
```

Exit codes:
- **0:** the scenario ran. A bad result is still a result, so Strobe can time both sides.
- **1:** the scenario could not measure: the app crashed or never showed a window, the service exited or didn't
  answer, or no sensors matched.
- **2:** bad usage.

Scenarios never touch the user's state file: each run uses its own file under `%TEMP%\tfcperf` and deletes it. The
`app` scenario gives the app a temporary settings folder too (`TINYFANCONTROL_APP_DATA`), and ends it by force, so its
tray icon lingers until the pointer passes over it. Hardware scenarios only read sensors; fan speeds are written only
to simulated fans.

## Verification loop

`tfcperf verify` builds the service and the app, tests this checkout, runs the scenarios that measure what recurs every
tick, and compares the median of every metric with this machine's baseline in `.issue/measurements/baselines/`. What a
run pays once, such as opening the hardware, isn't measured. With the default three runs it takes about 45 minutes.
Close the app and stop the service first, stay signed in, and leave the machine alone meanwhile: the app's window
opens for a few minutes of it.

The scenarios split what each way of running costs:

| Scenario in the results | What runs | Fan control |
|---|---|---|
| `service` | The service alone | complete: the service drives every curve |
| `tray` | The service, and the app in the tray: `tray.service.*` and `tray.app.*` | the same; the tray doesn't poll |
| `full-app` | The service, and the app with its window open: `full-app.service.*` and `full-app.app.*` | the same; the window polls every 2 s |
| `closed` | The service, and the app after its window was opened and closed: `closed.service.*` and `closed.app.*` | the same; a closed window doesn't poll |
| `window-cycles` | The app's window opened and closed 10 times: growth per cycle, which must stay near 0 | |
| `service-watched` | The service, polled like the app does, without the app | the same |
| `idle-tick` | Reading this machine's real hardware, which the service pays in every row above | |
| `sim-tick` | The tick alone, in process: allocations only | |

Real hardware shows more sensors when elevated, and the service runs as SYSTEM: run the loop elevated to measure what
users get. `idle-tick` only compares with a baseline measured at the same elevation.

```sh
dotnet run --project src/TinyFanControl.Perf -c Release -- verify

# Shorter, to see that it runs. CPU and memory only compare with a baseline measured for as long.
dotnet run --project src/TinyFanControl.Perf -c Release -- verify --runs 1 --warmup-s 15 --seconds 10

# Compare an earlier result again, without measuring.
dotnet run --project src/TinyFanControl.Perf -c Release -- verify --result artifacts/verify/<run>/result.json
```

It needs a Release build: a Debug one would measure Debug code, so it refuses. Each scenario runs in a process of its
own.

It exits 1 when the build or a test fails, when a scenario can't measure, or when one of these metrics is worse than
the baseline by more than:

| Metric | Tolerance |
|---|---|
| `alloc_bytes_per_tick` | 8 bytes |
| `cpu_mcycles_per_tick` | 20 % |
| `wakeups_per_tick` | 20 % or 0.5, whichever is larger |
| `hw_updates_per_tick` | 0.1 |
| `private_mb` | 5 % or 2 MB, whichever is larger |
| `threads` | 2 |
| `handles` | 20 |
| `private_mb_per_cycle` | 0.5 MB |
| `handles_per_cycle` | 2 |
| `threads_per_cycle` | 0.5 |

The other metrics are only shown. CPU, wakeups and memory only mean something on the machine that measured them, so
each machine has a baseline of its own, named after its CPU, such as `amd-ryzen-5-5600-6-core-processor.json`. A
machine without one yet compares only the `alloc_bytes_per_tick` of the simulated scenarios, which every machine
shares, with the most recent baseline of another machine, and
with no baseline at all there is nothing to fail. `--baseline <json>` compares with a file of your choice instead. Each
run leaves its `result.json`, `summary.md` and test reports in `artifacts/verify/`.

To set this machine's baseline, measure a commit and commit the file it writes; other machines' baselines stay as
they are. Uncommitted changes are refused; a regression is not, since accepting one is a reason to set a new baseline,
but it still exits 1.

```sh
dotnet run --project src/TinyFanControl.Perf -c Release -- verify --label baseline --update-baseline
```

Two more checks the loop leaves to you:

```powershell
# The tests that read this machine's real sensors. Read-only.
$env:TINYFANCONTROL_HARDWARE_TESTS = 1
dotnet test --project src\TinyFanControl.Hardware.Tests

# A live service's meter and runtime counters. An installed service needs an elevated shell.
dnx dotnet-counters monitor -n TinyFanControl.Service --counters TinyFanControl,System.Runtime
```

## Comparing two builds

`Compare-Perf.ps1` builds this checkout's harness twice, once against each side's `src/`, so both sides run
identical harness code. That includes base commits from before the harness existed. Base can be a git ref, checked out
into a temporary worktree, or a folder. Head defaults to this checkout.

The harness builds against the hardware backend API (`IHardwareBackend`, `HardwareRuntime`) and the meter
(`TinyFanControlMetrics`). A base from before them, or from before the rename to TinyFanControl, doesn't compile with
it: build that base's own `tfcperf` (`fcperf` before the rename) in its own checkout and run Strobe on the two executables directly.

```powershell
# Quick sanity check: each side once directly (prints its results) and once under `strobe run --check`.
.\src\TinyFanControl.Perf\Compare-Perf.ps1 -Base origin/v2 -Scenario 'ticks'

# Rigorous: Strobe's interleaved paired runs, with a verdict and confidence interval.
.\src\TinyFanControl.Perf\Compare-Perf.ps1 -Base origin/v2 -Scenario 'idle-tick --warmup-s 30 --seconds 30' -Paired

# GUI: {root} becomes each side's checkout; -BuildApp builds the WinUI app on both sides first.
.\src\TinyFanControl.Perf\Compare-Perf.ps1 -Base origin/v2 -BuildApp -Scenario 'gui --exe {root}\src\TinyFanControl.WinUI3\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\TinyFanControl.WinUI3.exe --seconds 20 -- --demo'
```

The script runs Strobe through Bun: `bunx` when it works, otherwise `mise exec bun@latest -- bunx`. Strobe
0.44.1 is pinned with `-StrobeVersion`. Build output, harness copies and Strobe's working folder go to
`artifacts/perf/`, which is git-ignored. The script works in Windows PowerShell 5.1 and PowerShell 7.

To call Strobe yourself, pass plain commands without quotes:

```powershell
bunx @hona/strobe@0.44.1 run --base "<base>\tfcperf.exe ticks" --head "<head>\tfcperf.exe ticks"
```

A command with quotes or shell operators runs through `cmd.exe`. Its `conhost` child then fails the run with
`RunIncomplete`. Add `--require-verdict` to exit 5 when Strobe can't decide.

## Reading results

- **What Strobe sees:** `cpu.work`, wall time and peak memory of the whole process tree. Most scenarios spend most of
  their time in startup and fixed waits, so a scenario-specific value (e.g. `idle_tick_ms`) usually moves much
  more than `cpu.work`. Report both.
- **`--check` is a single cold run per side:** a sanity check, not a verdict. Use `-Paired` for numbers you
  quote.
- **Compare like with like:** same machine, same power plan, same kind of shell. Unelevated, LibreHardwareMonitor
  only exposes some sensors (CPU and GPU on a typical laptop); elevated, it adds Super I/O and MSR-based ones.
- **Laptop dGPU:** on an Optimus/hybrid laptop the NVIDIA GPU sleeps between polls, and a query that wakes it
  costs hundreds of ms. Keep `--spacing-ms` long (2000, as in the service) when that is what you measure.
  Unelevated, `idle-tick` may find no CPU temperature and put its curve on the GPU: see its `curve_sensor`. Opening
  LibreHardwareMonitor wakes the dGPU, and `dgpu_off=0` means it hadn't gone back to sleep by the end: a longer
  warm-up helps.
- **CPU per tick:** compare `cpu_mcycles_per_tick`, which is exact. `cpu_ms_per_tick` moves in 15.6 ms steps, about as
  much as an idle service uses in several ticks; it only shows that the cycles make sense. `tfcperf` and the service it
  starts run without tiered JIT: with it, a method called once a tick is recompiled a minute or two in, and that
  background compiling was most of the per-tick number (24 against 2.3 Mcycles for the same work). `jit_methods` above
  0 means the window still paid for compiling.
- **Wakeups:** `wakeups_per_tick` counts context switches, each a thread waking to run. A thread that exits during
  the window takes its count along, so a thread started and ended each tick is missed; its cycles are not.
- **`service` single instance:** the scenario refuses to run while a service is running. Close the app too: it would
  poll the measured service, which then counts as watched.
- **`gui` single instance:** the app is single-instance, so `gui` refuses to run while it's already open unless
  you pass `--kill-existing`. `time_to_window_ms` is when the window handle appears, not first paint, so it is noisy.
- **`gui --minimize`:** waits `--settle-ms` before it minimizes, so don't make that 0. WinUI crashes (`0xC000027B`) when a
  window with `ExtendsContentIntoTitleBar` is minimized before its first layout, about 0.1 s after it appears. It isn't our
  code: a window with only a `TitleBar` crashes too, on Windows App SDK 2.5.1 to 2.7.1-experimental. The scenario reports
  a crash as `app_exited` and exits 1.
- **Locked session:** Strobe notes it in the result. Window rendering differs while the session is locked.

## Reference results

Single cold runs from the December 2026 Windows performance sweep (i7-10750H, GTX 1650 Ti Optimus, unelevated),
`v2` before → after each fix:

| PR | Scenario | Before | After |
|---|---|---|---|
| #1 | `ticks` | `curve_applies_pct=56` | `100` |
| #2 | `hw --filter intelcpu` | `tick_ms=9.07` | `5.43` |
| #3 | `idle-tick` | `idle_tick_ms=700.9` | `2.9` |
| #4 | `persist` / `unclean-exit` | `0/10` saves, `0/1` kept | `10/10`, `1/1` |
| #5 | `gui -- --demo` | `idle_cpu_ms_per_s` 29–45 | 15–19 |
