# 008 — Service runtime/GC settings not tuned for an idle daemon

- **Status:** Closed. Each setting was measured; one was worth it (`f2fc947`)
- **Area:** Service — `src/FanControl.Service/FanControl.Service.csproj`, `Program.cs`
- **Kind:** Memory
- **Priority:** Medium (outside Core, but the biggest memory levers)

## Problem
The daemon allocates almost nothing, but runs with default runtime settings sized for general apps.

## Proposed changes (measure each)
- `InvariantGlobalization=true`: avoids loading ICU (a few MB).
- `ConcurrentGarbageCollection=false`: removes the background GC thread.
- `ServerGarbageCollector=false`: makes workstation GC explicit.
- `GCConserveMemory`, or a smaller gen0 budget: the default heap is oversized for this workload.
- Disable the host's config file watcher (`hostBuilder:reloadConfigOnChange=false`).

## Notes
- No harness measures the service process yet: `fcperf gui` measures the WinUI app only. The plan adds a service soak.
- Measure after the .NET 11 retarget lands, because the runtime defaults may differ.

## Resolution
Only the gen0 budget is set (`System.GC.Gen0MaxBudget`, 1 MB, in the service's project file). By default it is the size
of the CPU's L3 cache, so a polled service lets garbage pile up to that before it collects.

## Evidence
`fcperf service` on simulated hardware, medians of 3. "Polled" is `--watched --poll-ms 50`, 40 times the app's rate, to
get within a minute where an open app gets in half an hour. Raw data: `measurements/knobs.tsv`.

| Setting | Idle private | Polled private | Polled CPU per tick | Verdict |
|---|---:|---:|---:|---|
| default | 9.9 MB | 17.0 MB | 193 Mcycles | |
| `GCgen0size=1 MB` | 10.5 MB | **10.7 MB** | 196 | adopted, as below |
| `InvariantGlobalization` | 9.6 MB | 18.6 MB | 185 | no: 1.6 MB of working set, shared Windows code, and culture lookups by name start to throw |
| `ConcurrentGarbageCollection=false` | 10.6 MB | 16.6 MB | 191 | no: at most one thread, and none when idle |
| `GCConserveMemory=5` | 10.5 MB | 18.6 MB | 188 | no effect |
| `reloadConfigOnChange=false` | 10.6 MB | 16.8 MB | 191 | no: 2 or 3 handles |
| `TieredPGO=0` | 10.7 MB | 16.6 MB | 202 | no: saves CPU only in the first minute |
| `ServerGarbageCollector=false` | | | | already the default |

`GCgen0size` can't be set in `runtimeconfig.json`; `System.GC.Gen0MaxBudget` can. The built service with and without it
(`measurements/gen0.tsv`): polled 17.4 → 13.4 MB, idle 10.4 → 10.5 MB, CPU within noise. `fcperf idle-tick` on real
sensors, with the same setting as `DOTNET_GCGen0MaxBudget`: 29.4 → 28.5 MB.
