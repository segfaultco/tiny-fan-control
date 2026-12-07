# Plan — Verification loop for memory and idle CPU

**Status:** implemented, except for 012. Revision 3 below says, item by item, what already existed, what was built and
what was dropped. It overrides the rest of this file, which stays as the original reasoning. Issue numbers are `.issue` files.
**Goal:** measure memory and idle CPU of the daemon before and after each fix, and turn each `.issue` item's
claim into a pass/fail check, so every item closes with evidence.

## Revision 3 — the plan against the code (at `f5416bc`)

The multi-backend work (`PLAN-hardware-backends.md`) closed most issues and built most of the seams, under other names.

**Already done:**

| Plan item | What exists |
|---|---|
| §1.3 test seam for LHM, routed updates | `LhmBackend(Func<LhmSession>)` over `FakeDesktop`; only `LhmSession.UpdateAsync` updates chips |
| §1.4 `LibreHardwareMonitorOptions`, §1.7 `Hardware:Groups` | `LhmOptions`, from `FanControl:Backends:lhm:*` (006) |
| §1.1 `TimeProvider` seam | `ControlPlanner` and the strategies take one. `FanCurve` and `TemperatureSensor` keep `Stopwatch`; their few timing tests run on real time, with slack |
| §1.7 `Hardware=Simulated`, `Simulation:*` | `FanControl:Backends:sim:Enabled`, with its own state file |
| §2 simulation project | `FanControl.Hardware.Simulation`, at the backend boundary instead of LHM's: every backend kind needs it, and `FakeDesktop` covers LHM's own code |
| §3a allocations per tick | `fcperf sim-tick` (no hardware) and `idle-tick` (LHM) |
| §4 tests for 001, 003, 004, 009, 010, 011, 014 | `BackendContractTests`, `LhmSessionTests`, `FanCurveTests`, `FanControlAppTests`, `FanDeviceTests`, `AttachFanControllerUseCaseTests` |
| 005 | `RefreshAsync` awaits each device in turn |

**Built:**

| Plan item | As |
|---|---|
| §1 metrics | `FanControlMetrics` in Core, as a static meter: backends are built without DI, and the CLI and `fcperf` have none. Three instruments: `fancontrol.hardware.updates`, `fancontrol.curve.failures`, `fancontrol.tick.duration` |
| §1.7 `FanControl:StatePath` | the same key |
| §3b soak | `fcperf service`, simulated hardware only, optionally with a polling client (`--watched`) |
| §3a, 005 watched tick | `fcperf sim-tick --watched` |
| §3b `updates per tick` | `fcperf idle-tick`, on real sensors. It confirms 001: one chip update per tick |
| §4 test for 002 | `LhmSessionTests`: a write updates no chip |
| §4 hardware tests | opt-in tests in `FanControl.Hardware.Tests`, read-only. No elevation needed: they only assert what holds for any chips LHM finds |
| §5, §6 results, comparison, orchestrator | one script, `benchmarks/Verify-Perf.ps1`, and `.issue/measurements/` |
| 008, 013 | measured with `fcperf service`, then fixed; see the issues |

**Dropped:**

| Plan item | Why |
|---|---|
| §1 `updates.coalesced`, `sensor.reads` | Nothing to count: one session update per tick replaced the cache, and a device read is a field read |
| §1 `fan.writes`, `curve.evaluations`, `ticks`, `tick.interval`, §1.2 `CurveApplyOutcome` | No reader. The simulated backend counts writes, `fcperf ticks` counts curve applications, and the tick histogram counts ticks |
| §1.6 `RefreshIntervalMs` | Nothing needs another interval |
| §3b hardware soak | It would drive the user's fans unattended. `fcperf idle-tick` measures the same tick on real sensors and a simulated fan; a runtime setting applies to it through the same `DOTNET_*` variable |
| §3b counters phase, `dotnet-tools.json` | `fcperf` listens to the meter in-process. For a live service, `dnx dotnet-counters` needs no manifest |
| §5 `expectations/NNN.json`, `NNN.json`, `baseline-initial.json` | Two open issues don't need claims as data. Each got its before/after table, with the raw runs in `measurements/` |
| §4 `BackgroundDaemonTimingTests`, moving `Task.Delay` tests to a fake clock | 004 is closed and guarded; optional in the original plan |

**Blocked:** 012. The unwatched half is done (an unwatched tick reads only the chips its curves need, tested by
`UpdateAsync_ReadsOnlyTheChipsOfTheDevicesInScope` and `Worker_TicksApplyCurvesOnlyWhileNoClientIsWatching`). Releasing
the lease on minimize waits for the WinUI minimize crash, and for the user to say whether a minimized window watches.

## Revision 2 — what changed since this plan was written

**Fixes landed without the loop.** 001, 002 and 004 are closed, and 003 is partly closed (idle ticks only apply curves).
Their evidence is single cold `fcperf` runs (`benchmarks/README.md`). Their acceptance checks in §4 stay in the plan
as **regression guards**, and 001's update-count claim is still unmeasured: the first counter run should confirm
one update per chip per tick.

**A process-level harness now exists:** `benchmarks/FanControl.Perf` (`fcperf.exe`, scenarios `ticks`, `hw`,
`idle-tick`, `persist`, `unclean-exit`, `gui`) and `benchmarks/Compare-Perf.ps1` (base-vs-head through Strobe).
Build on it instead of starting a parallel toolchain:

- **§3a (BenchmarkDotNet):** dropped. Add `alloc_bytes_per_tick` (via `GC.GetTotalAllocatedBytes(true)`) to the
  `ticks` and `idle-tick` scenarios instead. That covers 005 and 007 without a new package.
- **§3b (`soak.ps1`):** becomes an fcperf `service` scenario. It starts `FanControl.Service` in console mode with
  `--FanControl:StatePath` and reports `cpu_ms_per_tick`, `private_mb`, `working_set_mb`, `threads`, `handles`
  and `icu_loaded`. It optionally runs a polling client (`--watched`) to measure the watched path (012, 013).
  Strobe/`Compare-Perf.ps1 -Paired` gives the A/B verdict.
- **§6 (`verify.ps1`):** a thin wrapper. It builds, runs the tests, runs the fcperf scenarios, writes `result.json`
  and compares against `.issue/measurements/baseline.json`. The tolerance table in §5 is unchanged.
- **Still needed, unchanged:** `FanControlMetrics` (§1), the `TimeProvider` seam, the `IComputer` provider seam and
  `FanControl.Simulation` (§2). Today `hw` and `idle-tick` need real hardware and can't count updates per chip.
- **`StatePath` config key** (§1.7): still required. The fcperf scenarios use their own temp file, but the service
  scenario runs the real `Program.cs`.

**New items:**

| # | Hardware-free check | Measurement |
|---|---|---|
| 012 | Service test: an unwatched tick leaves unbound GPU hardware at 0 updates. WinUI: a minimized window releases its polling lease. | fcperf `service --watched` with a minimized client: updates per tick equal the unwatched case. |
| 013 | Gateway test: one `PipeSecurity` instance across requests. | fcperf `service --watched`: `cpu_ms_per_tick` and `handles` do not regress, ideally drop. |
| 014 | App test: save a curve on fan A, attach controller C to A, apply. C receives the write and nothing throws. | — |

**Updated fix order:**
1. **009** (fail-safe plus per-curve and per-tick error isolation). The daemon currently stops on any write failure,
   so every later soak depends on this.
2. **014**, which removes one source of those failures.
3. **012:** blocked by the WinUI minimize crash. Do the client-side lease release once that crash is understood.
4. **005, 010, 011-rest:** small, test-led.
5. **003-rest** (derived temperature filter), **007**, **013**.
6. **006, 008:** decisions driven by the Phase 0 matrices. Measure after the .NET 11 retarget lands.

`PLAN-hardware-backends.md` Phase 1 absorbs 003-rest, 006 and 010. Don't fix them twice.

**Decisions:** 003's policy is settled (bound-only while unwatched, everything while watched). 012 asks whether a
minimized window counts as "watching". The 009 fail-safe target is now tracked in `PLAN-hardware-backends.md`
(release to Auto, or 100 %).

## Constraints found in the code (commit `be6be5b`)

- Tests use xunit 2.9.3 with hand-written fakes, no mocking library. Timing tests use real `Task.Delay`
  (`TemperatureSensorTests`, `BackgroundDaemonTests`).
- No time seam: `FanCurve.cs:136` and `TemperatureSensor.cs:75` call `Stopwatch.GetTimestamp()` directly.
- `LibreHardwareMonitorProvider` builds and opens a concrete `Computer` in its constructor, so it can't run without hardware.
  LHM 0.9.6 exposes `IComputer`/`IHardware`/`ISensor`/`IControl` publicly, so a fake LHM tree is possible
  and the real provider code can run on top of it.
- No metrics or configuration: no `Meter`, no `IConfiguration` use, no `appsettings.json`. The refresh interval,
  state path and hardware groups are hard-coded.
- **Soak risk:** `FanControlAppPersister` always writes `%APPDATA%\modern-fan-control\fan-control-state.json`,
  so a measurement run would overwrite the user's real config.
- **Two-daemon risk:** the single-instance mutex is `Local\FanControlDaemon` (per session). It does not stop a console
  instance from running next to the installed service in session 0, so two processes could drive the fans.
- Only Windows PowerShell 5.1 is installed (no pwsh 7): scripts must avoid `??`, `&&`, `-AsHashtable`.
- `artifacts/` is already git-ignored. Raw run output goes there; condensed results go in `.issue/measurements/`.
- `FanControl.slnx` includes WinUI3, so the loop builds the projects it needs one by one.

## 1. Instrumentation (no behaviour change)

Use `System.Diagnostics.Metrics` (Meter) via `IMeterFactory`, not EventCounters. `dotnet-counters` reads Meters,
and the runtime's own `System.Runtime` metrics are a Meter on .NET 9+, so one tool covers both.
When nobody listens, the cost is near zero. Rules: cache tag strings, and guard calls with more than one tag by `instrument.Enabled`.

**New: `src/FanControl.Core/Diagnostics/FanControlMetrics.cs`** (meter `FanControl`)

| Instrument | Tags | Used by |
|---|---|---|
| `fancontrol.hardware.updates` | `hardware.id`, `hardware.type` | 001, 002, 003 |
| `fancontrol.hardware.updates.coalesced` | `hardware.id` | 001 |
| `fancontrol.sensor.reads` | `kind` (temperature, fan) | 003 |
| `fancontrol.fan.writes` | — | 002 |
| `fancontrol.curve.evaluations` | `outcome` | 004, 009 |
| `fancontrol.ticks`, `fancontrol.tick.duration`, `fancontrol.tick.interval` (ms) | — | 004 |
| `fancontrol.tick.errors` | — | 009 |

**Refactors (existing tests must stay green):**

1. **`TimeProvider` seam.** Add an optional `TimeProvider? timeProvider = null` to `TemperatureSensor` and `FanCurve`.
   `FanCurve` defaults to the sensor's provider, so the persister and use cases need no change.
2. **`FanCurve.ApplyAsync` returns `Task<CurveApplyOutcome>`**: `Applied`, `Throttled`, `WithinHysteresis`, `Unchanged`, with `FailSafe` added later by 009.
   Existing `await curve.ApplyAsync()` calls still compile.
3. **`LibreHardwareMonitorProvider` constructors:**
   - Keep the parameterless one.
   - Add `(LibreHardwareMonitorOptions, TimeProvider, FanControlMetrics)`, which opens a real `Computer`.
   - Add `(IComputer, TimeProvider, FanControlMetrics, Action? close = null)` as the test seam.
   - Route every `Update()` through one private `UpdateHardware(snapshot)` that records the metric.
   - Register it in DI through a factory lambda.
4. **New: `LibreHardwareMonitorOptions`** with `Motherboard`/`Cpu`/`Gpu`/`Controller` (all `true`). This is the switch for 006.
5. **`FanControlApp`** takes an optional `FanControlMetrics? metrics = null` and records curve outcomes and sensor reads.
6. **`BackgroundDaemon`** uses `new PeriodicTimer(interval, timeProvider)`, reads `RefreshIntervalMs` from config and records tick duration and interval.
7. **Service config keys** (command-line args already flow through `Host.CreateApplicationBuilder(args)`):
   - `FanControl:Hardware` = `Lhm` (default) | `Simulated`
   - `FanControl:Simulation:Profile` = `desktop`, plus `FanControl:Simulation:UpdateCostMicros`
   - `FanControl:StatePath` overrides the persister path (the safety fix for soaks)
   - `FanControl:RefreshIntervalMs` (default 2000)
   - `FanControl:Hardware:Groups:{Motherboard,Cpu,Gpu,Controller}`
   - Plus `AddMetrics()`, `AddSingleton(TimeProvider.System)` and `AddSingleton<FanControlMetrics>()`.

## 2. Simulation project — `src/FanControl.Simulation/`

Fakes that implement LHM's own interfaces. The real provider code, where 001, 002, 007 and 009 live, then runs in every hardware-free path.
Tests, benchmarks and the Service (`--FanControl:Hardware=Simulated`) all reference it. As a side effect, the daemon and WinUI can run without admin.

| Type | Implements | Key members |
|---|---|---|
| `SimulatedComputer` | `IComputer` | `Hardware`, `Accept`/`Traverse` |
| `SimulatedHardware` | `IHardware` | `UpdateCount`, `MaxConcurrentUpdates` (Interlocked), `UpdateCost` (busy spin standing in for ring-0 cost), `ResetCounters()` |
| `SimulatedSensor` | `ISensor` | value source applied on the parent's `Update()` (a skipped update leaves the value stale, like real LHM); can be `null` (009); `AcceptCount` (007) |
| `SimulatedControl` | `IControl` | `SoftwareWrites` |
| `SimulationProfiles` | — | `Desktop`: Super I/O sub-hardware with 7 fans/7 temps/7 controls; 16-core CPU with core temps, Distance to TjMax, Package, Max and Average; GPU with 3 temps, 1 fan and 1 control. Temperatures drift ±0.5 °C. `Minimal()` is for unit tests. |

Simulated identifiers mimic LHM's format (`/lpc/nct6798d/0/fan/0`) so fixture state files bind.

## 3. Harnesses

### 3a. Benchmarks — `benchmarks/FanControl.Benchmarks/` (BenchmarkDotNet, `[MemoryDiagnoser]`)

Each benchmark builds the full `FanControlApp` on `SimulationProfiles.Desktop` with a `FakeTimeProvider`.
Each invocation advances the fake clock 2 s, then calls `RefreshAsync`, so the throttles behave as they do in production.

| Benchmark | Params | Proves |
|---|---|---|
| `TickBenchmarks.Refresh` | `UpdateCostMicros` = 0, 50 | 0: managed overhead and bytes per tick (005, 003). 50: update reductions show up as time (001, 002, 003) |
| `ProviderBenchmarks.Enumerate` | — | startup allocations (007) |
| `CurveBenchmarks.Apply` | — | hot-path allocations (004, 009 regressions) |

### 3b. Process soak — `scripts/soak.ps1`

This runs the real `FanControl.Service.exe` (Release, console mode), because 006 and 008 depend on that process's runtimeconfig and loaded modules.

1. **Pre-checks:**
   - Hardware mode requires an elevated shell. Abort if `FanControlService` is running.
   - Run `dotnet tool restore`.
2. **Copy state** to the run folder and pass it as `--FanControl:StatePath`:
   - Simulated mode: `scripts/fixtures/soak-state.simulated.json`.
   - Hardware mode: a copy of the user's state. It is never written back.
3. **Warm up** for 120 s (tiered JIT and PGO tier-up).
4. **Phase A, no observer (10 min):**
   - Take ΔCPU time from the start and end.
   - Every 10 s, sample working set, private bytes, threads and handles.
   - Record whether `icu*.dll` is loaded.
   - All absolute numbers come from this phase.
5. **Phase B, counters (3 min):** `dotnet-counters collect --counters System.Runtime,FanControl --format json --duration 00:00:03:00`.
   Ratios and GC data come from here.
6. **Stop:** `Stop-Process`. The state is a temp copy, so skipping graceful persistence is fine.
7. **Summarise** into `soak.json`:
   - CPU: `cpuMsPerTick` (the main CPU metric), `cpuPctOneCore`
   - Memory: `workingSetMB`, `privateMB`, `gcHeapMB`, `allocBytesPerTick`, `gen0PerHour`
   - Process: `threads`, `handles`, `icuLoaded`
   - Tick loop: `hwUpdatesPerTick` (total and per `hardware.id`), `sensorReadsPerTick`, `curveThrottledPct`, `tickIntervalP50Ms`/`P99Ms`, `tickErrors`

**Variant matrices.** These run before any fix and need no rebuild:
- **008:** one soak per knob:
  - `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`
  - `DOTNET_gcConcurrent=0`
  - `DOTNET_gcServer=0`
  - `DOTNET_GCConserveMemory=5`
  - `DOTNET_GCgen0size`
  - `--hostBuilder:reloadConfigOnChange=false`
- **006:** hardware mode with `Groups:Gpu=false`, then `Groups:Controller=false`.

## 4. Issue → acceptance checks

Each check is written red-first in the fix's PR. The test files are new unless noted.

| # | Hardware-free test | Measurement claim |
|---|---|---|
| 001 | `FanControlAppRefreshTests`: one `RefreshAsync` on `Desktop` gives `UpdateCount == 1` per refreshed hardware. Provider test with `FakeTimeProvider`: two reads 100 ms apart give 1 update; after `Advance(250 ms)` the count is 2. | `hwUpdatesPerTick.total` goes from ≈ number of sensors to the number of distinct hardware. The before/after ratio confirms or refutes the "10–30×" estimate. Bench `Refresh(50µs)` is at least 5× faster. Real hardware is required to close. |
| 002 | Provider test: `UpdateSpeedHandler(55)` leaves `UpdateCount` unchanged and `SoftwareWrites == [55]`. | Updates per tick drop by the fan writes per tick. The effect is small at idle (hysteresis makes writes rare); say so in the record. |
| 003 | With 1 bound curve, hardware behind unbound sensors gets 0 updates on fast ticks and 1 per slow period; a snapshot refreshes the unbound sensors; no "Distance to TjMax" sensors are listed. | GPU updates per tick go to 0 when unbound; `sensorReadsPerTick` and `cpuMsPerTick` drop. Real hardware is required to close. |
| 004 | `FanCurveTimingTests`: a curve applied at t=0 applies again at t=1995 ms (`Applied`); same for `TemperatureSensor`. `BackgroundDaemonTimingTests`: 10 ticks with ±5 ms jitter give 10 curve applications. | `curveThrottledPct` goes from showing skipped ticks to < 1 %. `tickIntervalP99Ms` stays within 2000 ± 50. |
| 005 | Handlers wrapped in `await Task.Yield()` still give `MaxConcurrentUpdates == 1` on every hardware. | Bench `Refresh(0µs)` bytes per tick drop (no `List<Task>`/`WhenAll`). |
| 006 | Mapping test from options to `Computer` flags. | Real hardware only: Δ private and working-set MB and Δ threads per disabled group, then decide. |
| 007 | After construction, every `SimulatedSensor.AcceptCount == 1`, including sub-hardware sensors (currently 2). | `ProviderBenchmarks.Enumerate` bytes drop. |
| 008 | The script checks that the shipped `runtimeconfig.json` contains the chosen settings. | Per knob: `icuLoaded` goes true → false; threads drop by ≥ 1 with `gcConcurrent=0`; memory deltas recorded; `cpuMsPerTick` does not regress. Real hardware is required to close. |
| 009 | A `null` sensor value gives `null`/NaN, not 0. An invalid reading returns `FailSafe` and the fan gets the fail-safe speed without throwing. One throwing curve does not stop the others. The daemon survives a failing tick and `tick.errors == 1` (`MetricCollector<long>`). | `tickErrors == 0` on a healthy machine. |
| 010 | `FanDeviceTests` (extend): a fan reading 50 RPM, `UpdateSpeed(50)` still reaches the controller. | — |
| 011 | `EqualityTests`: a curve in a `HashSet` is still found after `ApplyAsync`; the hash is stable; equality is by `Id` only for all models. | — |

**Opt-in real-hardware tests — `tests/FanControl.Hardware.Tests/`**
- A `HardwareFactAttribute` skips each test unless `FANCONTROL_HARDWARE_TESTS=1` is set and the shell is elevated.
- Tests are **read-only**: they never call `SetSoftware`.
- Checks: per-hardware updates per tick (via `MeterListener`), the TjMax filter, and that enumeration finds sensors.

## 5. Results, baselines and comparison

- **Raw output** (git-ignored): `artifacts/verify/<yyyyMMdd-HHmmss>-<label>/`. It holds TRX files, the BenchmarkDotNet JSON, `samples.csv`, `counters.json`, `result.json` and `summary.md`.
- **Evidence (committed)** in `.issue/measurements/`:
  - `baseline-initial.json`: frozen, taken before the first fix.
  - `baseline.json`: rolling, updated after each merged fix.
  - `NNN.json`: the run that closed issue NNN.
  - `expectations/NNN.json`: the issue's claim as data, for example `{ "soak.simulated.hwUpdatesPerTick.total": { "max": 4 } }`.
    Keys: `max`, `min`, `equals`, `ratioToBaselineMax`, `ratioToBaselineMin`.
- **`result.json` contents:** `schema`, `label`, `commit`, `dirty`, `machine` (name, CPU, cores, OS, .NET, power plan), `tests`, `bench`, `soak.simulated`, `soak.hardware`.
  Hardware results are only compared on the same machine.
- **`scripts/compare-measurements.ps1`:**
  - Flattens both files to dotted paths and prints a Markdown table: Improved / Same / Regressed / ClaimMet / ClaimFailed.
  - Exits 1 on Regressed or ClaimFailed.

| Metric | Regression tolerance |
|---|---|
| Unit tests | any failure |
| `bench.*.allocBytes` | > max(1 %, 8 B) |
| `bench.*.meanNs` | > +20 % |
| `hwUpdatesPerTick`, `sensorReadsPerTick` | > +0.1 absolute |
| `cpuMsPerTick` | > +20 % (claims under 20 % need `-Runs 3` medians) |
| `privateMB`, `workingSetMB` | > max(5 %, 2 MB) |
| `gcHeapMB` / `allocBytesPerTick` / `gen0PerHour` | > +10 % / +10 % / +20 % |
| `threads` | > +1 |
| `curveThrottledPct` / `tickErrors` | > +1 pt / > 0 |

## 6. Orchestrator — `scripts/verify.ps1` (PowerShell 5.1)

```
param([string]$Label = 'local',
      [ValidateSet('None','Simulated','Hardware','Both')][string]$Soak = 'None',
      [int]$SoakMinutes = 10, [int]$WarmupSeconds = 120, [int]$Runs = 1,
      [string]$Bench = '*', [switch]$SkipBench,
      [string[]]$EnvVar = @(),      # 'NAME=VALUE' — survives `powershell -File`, unlike a hashtable
      [string[]]$ServiceArgs = @(),
      [string]$Baseline = '.issue/measurements/baseline.json', [string]$Expect,
      [switch]$UpdateBaseline, [switch]$NoFail)
```

1. **Build** in Release: Service, Simulation, the test projects and Benchmarks, one by one (skipping WinUI3).
2. **Test:** `dotnet test -c Release --no-build --logger trx`.
   With a hardware soak in an elevated shell, also run Hardware.Tests with `FANCONTROL_HARDWARE_TESTS=1`.
3. **Benchmarks:** `dotnet run -c Release --project benchmarks/FanControl.Benchmarks -- --filter * --exporters json --artifacts <run>/bench`, then condense mean and allocated bytes.
4. **Soak:** run `soak.ps1` per mode `-Runs` times and take the median.
5. **Compare:** merge everything into `result.json`, run `compare-measurements.ps1` and print `summary.md`.
6. **`-UpdateBaseline`:** refuse on a dirty tree, otherwise copy to `$Baseline`.

```powershell
dotnet tool restore                                                       # .config/dotnet-tools.json pins dotnet-counters
powershell -File scripts/verify.ps1                                       # quick loop: build + tests + bench + compare
powershell -File scripts/verify.ps1 -Label 001 -Soak Simulated -Expect .issue/measurements/expectations/001.json
# elevated, installed service stopped:
powershell -File scripts/verify.ps1 -Label 001 -Soak Both -Expect .issue/measurements/expectations/001.json
powershell -File scripts/verify.ps1 -Label 008-gcConcurrent -SkipBench -Soak Simulated -EnvVar 'DOTNET_gcConcurrent=0'
powershell -File scripts/verify.ps1 -Label 006-nogpu -SkipBench -Soak Hardware -ServiceArgs '--FanControl:Hardware:Groups:Gpu=false'
```

## 7. Ordering

### Phase 0 — before any fix (no behaviour change, small PRs)
1. **Seams:** `TimeProvider`, the provider's `IComputer` constructor, `LibreHardwareMonitorOptions`, the Service config keys (especially `StatePath`) and `CurveApplyOutcome`.
   Optionally move the `Task.Delay` tests to `FakeTimeProvider`.
2. **Metrics:** `FanControlMetrics`, wired in.
3. **Simulation:** `FanControl.Simulation` and the Service's `Hardware=Simulated` mode.
4. **Harness:** benchmarks, Hardware.Tests (skipped by default), scripts, fixture state file and `.config/dotnet-tools.json`.
5. **Baselines:**
   - Simulated: `verify.ps1 -Label baseline -Soak Simulated -Runs 3 -UpdateBaseline`, then copy the result to `baseline-initial.json`.
   - Elevated hardware run with `-Runs 3`.
   - The 008 and 006 matrices. Commit everything under `.issue/measurements/`.

Instrumentation lands before the baseline, so "before" and "after" are measured the same way.

### Per-fix workflow
1. **Red:** on branch `fix/NNN-…`, add the §4 tests and `expectations/NNN.json`. `verify.ps1 -SkipBench` must fail for the right reason.
2. **Green:** implement the fix. `verify.ps1 -Label NNN [-Soak …] -Expect …` must pass with no regressions against `baseline.json`.
3. **Record:**
   - Commit `.issue/measurements/NNN.json`.
   - Add a `## Verification` section to the issue: commit, command, and the before/after table.
   - Mark the README row closed.
4. **Re-baseline:** after merge, on a clean tree, run `-UpdateBaseline`.
5. **Final:** compare the last result against `baseline-initial.json`.

### Fix order (superseded by Revision 2 above)
1. **009:** safety first; it also adds per-tick error isolation that every later soak relies on.
2. **004:** throttle tolerance (uses the time seam).
3. **011, 010:** small, test-led.
4. **005:** sequential refresh. Coalescing state is not thread-safe, so this goes before 001 and 002.
5. **002, then 001.**
6. **003:** after the policy decision below.
7. **007.**
8. **006, 008:** decisions driven by the Phase 0 matrices. Doing them last keeps process-level memory shifts out of the other comparisons.

Real-hardware soaks are required to close 001, 003, 006 and 008.

## 8. Risks

- **Release only.** BenchmarkDotNet refuses Debug; tests also run in Release so there is one build.
- **Dev-box noise:**
  - Use `cpuMsPerTick` (CPU time ÷ ticks) rather than CPU %.
  - Warm up 120 s and soak at least 10 min. Windows CPU-time accounting has ~15.6 ms granularity, about 1 % error over 10 min.
  - Use 3-run medians for small claims, record the power plan, and never compare across machines.
- **Observer effect.** `dotnet-counters` adds threads and CPU, so absolute numbers come only from phase A.
- **Admin and driver:**
  - Hardware runs need an elevated shell and LHM's ring-0 driver.
  - `dotnet-counters` must run at the same elevation as the daemon.
  - Always run the daemon as a console process; the script refuses if the installed service is running.
- **User data and fans:**
  - Soaks always use a copied state file.
  - Hardware soaks drive real fans through the user's curves, so run them supervised.
  - Hardware tests never write fan speeds.
- **LHM thread safety.** 001's per-hardware cache and 003's refresh-on-snapshot both risk `Update()` running on the IPC gateway thread.
  Either route snapshot refreshes through the tick loop or use one lock in the provider.
  `MaxConcurrentUpdates == 1` tests guard this, including a gateway-plus-tick test for 003.
- **Simulation fidelity.** Simulated update counts and allocations are hard evidence; simulated CPU time only shows direction.
  CPU and memory claims for 001, 003, 006 and 008 close only on hardware numbers.
- **008 side effects:**
  - `InvariantGlobalization` changes culture-sensitive formatting: check logs, the persisted JSON and LHM names.
  - `GCConserveMemory` and a smaller gen0 budget trade CPU for memory: read `gen0PerHour` together with `cpuMsPerTick`.
- **011 ripple.** Before switching models to `Id`-only equality, grep for `with {`, `Distinct` and `Contains` on models.

## Decisions needed

- **003 refresh policy:** *(settled in `1273d4d`: bound-only while unwatched, everything while a client watches.)*
  Original options: bound-only refresh plus a 5 s or 10 s slow refresh, or refresh on snapshot.
  Also decide whether WinUI tray polling counts as "idle"; if it does, add a soak client that polls `RequestSnapshotMessage`.
- **009 fail-safe speed:** fixed 100 % or a configurable value.
- **Version pins** (not checked offline): pin whatever `dotnet add package` / `dotnet tool install --local` resolve for
  BenchmarkDotNet 0.15.x, Microsoft.Extensions.TimeProvider.Testing 10.x, Microsoft.Extensions.Diagnostics.Testing 10.x and dotnet-counters 9.x+.
