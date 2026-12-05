# 004 — Throttle interval equals timer period, so ticks get skipped

- **Status:** Closed — fixed in `056b08d` (`fix(core): stop skipping control ticks on early timer fires`), test hardened in `e421656`
- **Area:** Core — `src/FanControl.Core/Models/ProbeSchedule.cs`, `FanCurve.cs:204-208`, `TemperatureSensor.cs:85-90`
- **Kind:** Correctness (timing)
- **Priority:** Medium

## Problem (as found at `05b0ea8`)
`FanCurve` and `TemperatureSensor` skipped work if less than `ProbeIntervalMs` (2000 ms) had elapsed, and the daemon
timer also fires every 2000 ms. Ticks landing a few ms early were skipped, so curves ran every other tick.

## Resolution
`ProbeSchedule.IsDue` treats a probe as due once 90 % of the interval has elapsed.

## Evidence
`fcperf ticks`: `curve_applies_pct` 56 → 100 (single cold run, `benchmarks/README.md`).

## Notes
- Still no `TimeProvider` seam: timing tests rely on real delays and need generous slack under parallel test load.
  The seam is Phase 0 of `PLAN-verification-loop.md`.
