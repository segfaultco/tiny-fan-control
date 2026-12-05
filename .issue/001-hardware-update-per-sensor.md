# 001 — Hardware updated once per sensor instead of once per tick

- **Status:** Closed — fixed in `969f1c6` (`perf(core): read each hardware chip once per tick, not once per sensor`)
- **Area:** Core — `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs`
- **Kind:** Idle CPU
- **Priority:** High

## Problem (as found at `05b0ea8`)
Every fan and temperature refresh handler called `snapshot.Hardware.Update()` before reading its value.
In LibreHardwareMonitor, `IHardware.Update()` re-reads *every* sensor on that chip, so each tick updated the
same hardware once per sensor it exposes (Super I/O port reads, per-core MSR reads, GPU driver queries).

## Resolution
`UpdateHardware()` (`LibreHardwareMonitorProvider.cs:119-134`) skips `Update()` when the same hardware was updated
within `UpdateCoalescingWindow` (250 ms, `:11`), measured from the end of the previous update, under a lock.

## Evidence
- Commit message: the CPU package was re-read 15× per tick and the NVIDIA GPU 2× (i7-10750H, GTX 1650 Ti, unelevated).
- `fcperf hw --filter intelcpu`: `tick_ms` 9.07 → 5.43 (single cold run, `benchmarks/README.md`).
- Not yet verified: the update count per hardware per tick was never counted directly, and the "10–30×" estimate
  was not confirmed (measured ≈1.7× time reduction on CPU-only, unelevated). The `fancontrol.hardware.updates`
  counter in `PLAN-verification-loop.md` should be used as a regression guard once it exists.

## Notes for later
- Startup still calls `hardware.Update()` directly in `UpdateVisitor.VisitHardware` (`:171`), bypassing the cache.
  That is one update per chip at startup; harmless.
- `PLAN-hardware-backends.md` Phase 1 replaces this with one update per backend per tick.
