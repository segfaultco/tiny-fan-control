# 009 — Missing reading becomes 0 °C, and one failing write stops the daemon

- **Status:** Closed — fixed by Phase 1 of [the backend plan](PLAN-hardware-backends.md): missing readings stay `null`, a failing curve
  releases its fans to firmware control while the other curves still run, and the service and CLI daemons log the
  failure and keep ticking.
- **Area:** Core / Service — `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs:56`, `:103`;
  `src/FanControl.Core/Models/FanCurve.cs:202-256`; `src/FanControl.App/FanControlApp.cs:154-162`;
  `src/FanControl.Service/Services/BackgroundDeamon.cs:30-43`
- **Kind:** Safety bug
- **Priority:** High

## Problem 1: a missing reading reads as 0 °C
The refresh handlers return `snapshot.Sensor.Value ?? 0`. When a sensor has no reading, the curve sees 0 °C and
drives its fans to minimum, which is the opposite of fail-safe. `FanCurve.ApplyAsync` would throw on `null` (`:213-217`),
but it never gets the chance.

## Problem 2: one exception ends the control loop
- `FanCurve.ApplyAsync` now isolates fans within one curve, but then rethrows the failure, or an `AggregateException`
  when several fans fail (`:235-252`).
- `FanControlApp.ApplyCurvesAsync` applies curves one after another with no catch, so a throwing curve skips every
  curve after it.
- `BackgroundDeamon.ExecuteAsync` has no catch around the tick either. A single exception from a fan write (e.g.
  `InvalidOperationException` from a fan without a controller, see 014, or `ArgumentOutOfRangeException` from
  `MinimumSpeed`/`MaximumSpeed`) leaves the loop. With the default `BackgroundServiceExceptionBehavior.StopHost`,
  the whole service stops.

If problem 1 is fixed naively by propagating `null`, problem 2 turns it into "a missing sensor stops the service every time".

## Proposed fix
- Return `null`/`NaN` for missing readings instead of `0`.
- In `FanCurve`, on an invalid reading, apply a fail-safe speed (100 % or release to Auto; the decision is open in
  `PLAN-hardware-backends.md`) without throwing.
- Catch per curve in `ApplyCurvesAsync`/`RefreshAsync`, and per tick in `BackgroundDeamon` and the CLI `DaemonCommand`.
  Log the failure and keep ticking.
