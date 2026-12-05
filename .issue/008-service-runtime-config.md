# 008 — Service runtime/GC settings not tuned for an idle daemon

- **Area:** Service — `src/FanControl.Service/FanControl.Service.csproj`, `Program.cs`
- **Kind:** Memory
- **Priority:** Medium (outside Core, but the biggest memory levers)

## Problem
The daemon allocates almost nothing, but runs with default runtime settings sized for general apps.

## Proposed changes (measure each)
- `InvariantGlobalization=true` — avoids loading ICU (a few MB).
- `ConcurrentGarbageCollection=false` — removes the background GC thread.
- `ServerGarbageCollector=false` — make workstation GC explicit.
- `GCConserveMemory` or a smaller gen0 budget — default heap is oversized for this workload.
- Disable the host's config file watcher (`hostBuilder:reloadConfigOnChange=false`).
