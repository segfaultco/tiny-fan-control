# Addendum to the verification loop plan: a native .NET measurement toolchain

**Status:** proposed. It adds to [PLAN-verification-loop.md](PLAN-verification-loop.md), whose implementation
has already started. Where the two disagree, this addendum wins for the sections listed under "What this replaces".
**Goal:** record everything each `.issue` item needs to be closed with evidence, using only .NET and Windows APIs:
no Strobe, no Bun, no mise, no `dotnet-counters` install.

## Why the current comparison is not enough

1. **The statistics are on the wrong number.** Strobe only sees CPU, wall time and peak memory for the whole
   process. Most of an `fcperf` run is startup and fixed `Task.Delay` waits, so a paired Strobe verdict mostly
   measures startup noise. The numbers that matter (`idle_tick_ms`, `tick_ms`, `curve_applies_pct`) are printed,
   but nothing compares them across runs.
2. **The evidence is thin.** Each closed issue rests on one cold run, with no spread, no commit and no machine
   details recorded. 001's claim, one update per chip per tick, has never been counted.
3. **Idle CPU is measured with a coarse clock.** `Process.TotalProcessorTime` (`GetProcessTimes`) moves in steps
   of about 15.6 ms. A daemon tick that costs about 1 ms falls below that resolution, so `idle_cpu_ms_per_s`
   over 20 s is mostly rounding.
4. **Too many outside tools.** Strobe runs through Bun, which runs through mise. A command with quotes goes
   through `cmd.exe`, whose `conhost` child then fails the run with `RunIncomplete`.
5. **Coverage gaps:**
   - Nothing measures the real service process, which 008, 012 and 013 depend on.
   - Nothing counts allocations.
   - Every hardware scenario needs real hardware.
   - `idle-tick` finds `ApplyCurvesAsync` by reflection.

**Kept as they are:**
- the `fcperf` scenarios and their names;
- building one copy of the harness against each side's `src/` through `RepoRoot`, which works for base commits
  from before the harness existed;
- the exit-code rules (0 ran, 1 could not measure, 2 bad usage);
- throwaway state files under `%TEMP%\fcperf`.

## What this replaces

| Plan section | Replaced by |
|---|---|
| Revision 2: "Strobe/`Compare-Perf.ps1 -Paired` gives the A/B verdict" | `fcperf compare` (below) |
| §3b Phase B (`dotnet-counters collect`) and the `dotnet tool restore` pre-check | The service recorder (below). Phase A and Phase B merge into one window. |
| §5 `scripts/compare-measurements.ps1` | `fcperf compare --against <result.json>`, and `fcperf check` |
| §6 `scripts/verify.ps1` | `fcperf verify`. A PowerShell wrapper is optional and only calls it. |
| `benchmarks/Compare-Perf.ps1`, and the Strobe sections of `benchmarks/README.md` | Deleted once `fcperf compare` works |

Unchanged:
- §1 instruments and refactors;
- §4 acceptance checks;
- the §5 tolerance values, which move into a JSON file;
- the §5 evidence layout under `.issue/measurements/`.

## Principle: counts decide, timings inform

Most idle-CPU and memory problems in `.issue` show up as **counts**: chip updates, sensor reads, fan writes, curve
outcomes, allocated bytes, wake-ups. Counts don't vary from run to run, so they can be checked exactly, in CI,
without hardware. Timings vary with the machine, so they are reported as a distribution with a confidence
interval. They decide a verdict only when the interval clears the tolerance.

| Layer | Tool | Runs | Decides |
|---|---|---|---|
| **1. Count tests** | xUnit with `MetricCollector<T>` (`Microsoft.Extensions.Diagnostics.Testing`), `FakeTimeProvider`, simulated hardware, and `GC.GetAllocatedBytesForCurrentThread()` | Every build and PR | Exact: updates per chip, reads, writes, curve outcomes, tick errors, bytes per tick |
| **2. In-process scenarios** | `fcperf` scenarios with an in-process `MeterListener`, N repetitions, real or simulated hardware | Per fix, on demand | Per-tick timing distribution and the counts on real hardware |
| **3. Process scenarios** | `fcperf service` / `fcperf gui`: start the real exe and measure it from outside | Per fix, and the 006/008 matrices | CPU, wake-ups, memory, threads, handles, loaded modules |
| **Compare** | `fcperf compare` | Per fix | A verdict per metric, plus `result.json` and `summary.md` |

## Where the counters hook in

The `FanControl` meter and instruments from §1 stay. The hook point depends on which code is in `v2`:

- **Today's `LibreHardwareMonitorProvider`:** in `UpdateHardware`, as §1.3 says.
- **After the hardware-backends Phase 1 lands** (branch `t3/1826cd82`, not yet merged), every read goes
  through `IHardwareSession.UpdateAsync(ReadScope, …)`:
  - A `MeteredHardwareSession` decorator counts `fancontrol.sensor.reads`, `fancontrol.fan.writes` and the session
    update count for every backend at once.
  - `LhmSession` also counts `fancontrol.hardware.updates` per chip (`hardware.id`). Only LHM knows about chips.
  - `FanControl.Hardware.Simulation` (`SimulatedBackend`, which already has a `Reads` counter) becomes the
    simulated hardware for layers 1 to 3. This replaces §2's fake `IComputer` tree for everything except
    the 007 checks, which test LHM's visitor and still need the fake tree.

Scenarios built against a base commit from before the meter existed report process-level metrics only. Their
count columns show `n/a`, never 0.

## What is recorded

### Process metrics (layer 3; layer 2 measures its own process)

| Metric | Source | Issues | Notes |
|---|---|---|---|
| `cpu_cycles_per_tick` | `QueryProcessCycleTime` (kernel32) | all CPU claims | Precise at any duration. This is the primary CPU metric. |
| `cpu_ms_per_tick` | `GetProcessTimes` over the whole window | all CPU claims | Coarse; only meaningful over windows of several minutes. Reported beside cycles because cycles vary with clock speed. |
| `wakeups_per_s` | Sum of `ContextSwitches` over the process's threads (`NtQuerySystemInformation(SystemProcessInformation)`), sampled at the start and end | 004, 012, 013 | No elevation needed. Wake-ups keep a laptop out of deep idle states more than CPU % does. The 3 threads with the most switches are listed with their `GetThreadDescription` names. |
| `private_mb`, `working_set_mb`, `peak_working_set_mb` | `GetProcessMemoryInfo` | 006, 008 | Sampled every 10 s. The median and the last sample are reported. |
| `threads`, `handles` | `Process` | 006, 008, 013 | Same sampling |
| `modules` (list), `icu_loaded` | `Process.Modules` at the end | 008 | The full list is kept in the raw output. |

### Runtime and daemon metrics (inside the measured process)

- **Runtime:** `GC.GetTotalAllocatedBytes`, `GC.GetGCMemoryInfo` (heap size, fragmentation), `GC.CollectionCount(0/1/2)`,
  `ThreadPool.ThreadCount` and `GCSettings.IsServerGC`/`LatencyMode`.
- **Daemon:** every `FanControl` instrument: totals, per-tick rates, and for `tick.duration` and `tick.interval` the p50, p95, p99 and max.
- **In the service**, a recorder collects all of this. It is off by default and turned on by
  `--FanControl:Diagnostics:SnapshotPath=<file>` and `…:SnapshotIntervalSeconds` (default 30).
  - It uses a `MeterListener` plus the GC APIs, and appends one JSON line per interval.
  - At a 30 s interval its own cost is negligible next to 15 ticks. It is the same in every run, so it cancels out in A/B comparisons.
  - No EventPipe session is used: parsing EventPipe adds a dependency, and the session itself costs the
    target CPU (that is why §3b had a separate counters phase).

### Run conditions (recorded with every run)

Two runs are only comparable if these match. `fcperf compare` flags any field that differs between base and head,
and refuses to give a timing verdict when power source, elevation or machine differ.

| Field | Source |
|---|---|
| `commit`, `dirty`, `branch` | `git` (the harness passes it in) |
| `machine`, `cpu`, `cores`, `os_build`, `dotnet_runtime` | `Environment`, registry, `RuntimeInformation` |
| `elevated` | `WindowsIdentity` / token elevation |
| `power_source`, `battery_pct` | `GetSystemPowerStatus` |
| `power_plan` | `PowerGetActiveScheme` |
| `timer_resolution_ms` | `NtQueryTimerResolution` (another app, like a browser, can raise it and change wake-up counts) |
| `session_locked` | `WTSQuerySessionInformation` |
| `system_busy_pct` | `GetSystemTimes` over the 5 s before the run |
| `hardware_inventory` | Number of chips, fans, controllers and temperatures the backend exposes, plus a hash of their ids. Elevated and unelevated runs differ here. |
| `service_running` | Whether the installed `FanControlService` is running (two daemons would share the hardware) |

## `fcperf` commands

The handwritten `Options` parser moves to System.CommandLine 3, which the repo already uses.

| Command | Does |
|---|---|
| `fcperf <scenario> [options] [--json <file>]` | Runs one scenario once. Prints `key=value` as today. With `--json`, also writes the result with run conditions. |
| `fcperf compare --base <ref\|dir> [--head <ref\|dir>] --scenario "<args>" [--pairs 10] [--warmup 1] [--build-app]` | Builds both sides with the `RepoRoot` trick and alternates runs base, head, head, base… so drift hits both sides equally. Discards warm-up runs and gives a per-metric verdict. |
| `fcperf compare --against <result.json> …` | Compares a fresh head run with a stored result instead of building a base. |
| `fcperf service [--hardware simulated\|lhm] [--watched] [--minutes 10] [--warmup-s 120] [-- <service args>]` | Plan §3b, all in C#. It copies a fixture state file, starts `FanControl.Service.exe` in console mode with `--FanControl:StatePath` and the recorder turned on, warms up, then measures. `--watched` runs a client that polls over the real IPC pipe every 2 s, like the WinUI window. It refuses to start while the installed service is running or another daemon holds the mutex. |
| `fcperf gui …` | Today's scenario with cycles, wake-ups and run conditions added. |
| `fcperf check --result <result.json> --expect .issue/measurements/expectations/NNN.json` | Checks an issue's claim (§5 key schema: `max`, `min`, `equals`, `ratioToBaselineMax`, `ratioToBaselineMin`). Exits 1 if the claim fails. |
| `fcperf verify [--label] [--soak none\|simulated\|hardware\|both] [--update-baseline]` | §6: builds, runs `dotnet test`, runs the scenarios, writes `result.json`, compares with `.issue/measurements/baseline.json` and checks `--expect`. Process work goes through `Process` and the test run through `dotnet test --report-trx`. |

## Statistics

- **Counts:** compared exactly. Any change is a verdict, `Improved` or `Regressed`; noise is not a reason.
- **Timings, CPU, wake-ups, memory:**
  - For each metric, take the per-pair differences (head − base), then the median difference.
  - Get a 95 % bootstrap confidence interval for it (10,000 resamples, fixed seed, so a report can be reproduced).
- **Verdict:**
  - `Improved` / `Regressed` when the whole interval is past the tolerance on one side.
  - `Same` when the interval lies inside ±tolerance.
  - `Inconclusive` otherwise; the summary suggests more `--pairs`.
- **Tolerances:** in `benchmarks/tolerances.json`, with the §5 table as starting values. New entries:
  `wakeups_per_s` > +10 %, `cpu_cycles_per_tick` > +10 %.
- **Implementation:** about 60 lines of plain C#. Perfolizer, which BenchmarkDotNet uses for its statistics,
  would work too, but its API changes between versions, and the harness needs only one statistic.

## Output

- **Raw runs** (git-ignored): `artifacts/perf/<yyyyMMdd-HHmmss>-<label>/`. It holds every run's JSON, the
  recorder's JSON lines, the sampled process metrics as `samples.csv`, `result.json` and `summary.md`.
- **`result.json`:** the §5 schema, plus `conditions` (the run-conditions table) and, for each metric:
  - `samples`;
  - `median`, `p95`, `min`, `max`;
  - `kind`: `count`, `timing` or `gauge`, which picks the comparison rule.
- **`summary.md`:** one table per scenario with columns metric / base / head / Δ / 95 % CI / verdict, then the
  flagged run conditions. Written so it can be pasted into a PR description as is.
- **Evidence:** the evidence files are unchanged (`.issue/measurements/baseline*.json`, `NNN.json`, `expectations/NNN.json`).
  A closed issue links its `NNN.json`.

## Order of work

This fits into the plan's Phase 0, which is in progress. It doesn't change the fix order in Revision 2.

1. **Run conditions and `--json`** on the existing scenarios. This needs no product change, and every later
   number is then comparable.
2. **`fcperf compare`** with the statistics, then delete `Compare-Perf.ps1` and the Strobe text in the README.
   Re-run the reference results as paired runs and mark the old single cold runs as such.
3. **Process metrics** (cycles, wake-ups, memory sampling) in a shared `ProcessProbe`, used by `gui` and `service`.
4. **The meter and the service recorder**, which are §1 plus the config keys. Hook them as described in "Where the counters hook in".
5. **`fcperf service`**, with `--watched`, the IPC polling client. This is the first measurement of 012 and 013.
6. **Count tests** for the open issues, written red-first in each fix's PR (§4).
7. **`fcperf check` and `fcperf verify`.**

Steps 1–3 need nothing from the product and can start now. Step 4 depends on whether the hardware-backends
branch has landed.

## Risks

- **Cycle counts vary with CPU frequency.** The same work costs different cycles on AC and on battery, and turbo
  shifts them too. That's why `power_source` mismatches block a timing verdict, and why `cpu_ms_per_tick` is reported alongside.
- **`NtQuerySystemInformation` is only partly documented** (`winternl.h`). Its layout has been stable for decades.
  If the call fails, read `Thread(*)\Context Switches/sec` from PDH instead, and record which source was used.
- **A small number of pairs gives wide intervals.** `Inconclusive` is an honest answer. The default of 10 pairs
  suits `idle-tick`; `service` runs take minutes each, so use 3–5 pairs there and rely on counts.
- **The recorder is code in the product.** It stays off unless the config key is set, and a unit test checks
  that no listener is registered when it is off.
- **Elevation:** `hw`, `idle-tick` and `service --hardware lhm` show more sensors when elevated. The
  `hardware_inventory` hash makes such a mix visible instead of silently comparing different sensor sets.
