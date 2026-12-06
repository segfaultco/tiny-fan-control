# 003 — Every sensor refreshed every tick, even unused ones

- **Status:** Partially fixed — `1273d4d` (`perf(service): stop waking the dGPU on idle ticks`) closed the idle case.
  Part 1 is fixed (see below); part 2 remains open, tracked by 012.
- **Area:** Core / App / Service — `src/FanControl.Service/Services/BackgroundDeamon.cs:30-43`,
  `src/FanControl.Service/Services/ClientActivity.cs`, `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs:89-109`
- **Kind:** Idle CPU
- **Priority:** Medium

## Problem (as found at `05b0ea8`)
`RefreshAsync` refreshed all fans and temperature sensors every 2 s, whether or not a curve used them or a UI was connected.

## What was fixed
`ClientActivity` records the last IPC request. While a client has asked for state in the last 10 s
(`ClientActivity.WatchWindow`), ticks call `RefreshAsync` (everything). Otherwise they call `ApplyCurvesAsync`,
which reads only the sensors bound to curves. The CLI daemon only applies curves.

Evidence: `fcperf idle-tick`: `idle_tick_ms` 700.9 → 2.9 on an Optimus laptop (no dGPU wake), single cold run.

## Fixed
1. **Derived temperatures were still enumerated.** The provider listed every LHM temperature, including "Distance to
   TjMax". Fixed in hardware-backends Phase 2: LhmSession drops Distance to TjMax, from the temperature sensors and from
   the chips an update reads. Evidence: `LhmSessionTests.OpenAsync_LeavesOutDistanceToTjMax`.

## Still open
1. **"Watched" is true whenever the main window exists, even minimized.** See **012**. The full refresh, including
   the dGPU wake, then runs every tick for as long as the app window is open.

## Notes
- After a long unwatched period, the first snapshot a client gets returns stale values for unbound sensors and fans
  (the refresh only starts on the next tick), and snapshots carry no timestamp to show that. That's a cosmetic issue.
- `PLAN-hardware-backends.md` Phase 1 absorbs the rest of this item.
