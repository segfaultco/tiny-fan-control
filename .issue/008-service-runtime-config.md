# 008 — Service runtime/GC settings not tuned for an idle daemon

- **Status:** Open (`FanControl.Service.csproj` unchanged apart from retargeting)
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
