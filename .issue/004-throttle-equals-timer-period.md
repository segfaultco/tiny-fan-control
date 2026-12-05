# 004 — Throttle interval equals timer period, so ticks get skipped

- **Area:** Core — `src/FanControl.Core/Models/FanCurve.cs:137`, `src/FanControl.Core/Models/TemperatureSensor.cs:77`
- **Kind:** Correctness (timing)
- **Priority:** Medium

## Problem
`FanCurve` and `TemperatureSensor` skip work if less than `ProbeIntervalMs` (2000 ms) has elapsed.
The daemon timer also fires every 2000 ms. A few milliseconds of jitter makes elapsed time ~1999 ms,
so that tick is skipped and curves effectively run every 4 s at irregular moments.

## Proposed fix
Allow tolerance (e.g. `elapsed >= interval - 10%`), or let the tick loop own timing and drop the per-object throttle.

## Acceptance
- Unit test: with a fake clock, a curve applied at t=0 applies again at t=1995 ms.
