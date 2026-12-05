# 009 — Missing sensor reading becomes 0 °C and drops fan to minimum

- **Area:** Core — `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs:49`, `:94`
- **Kind:** Safety bug
- **Priority:** High

## Problem
Refresh handlers return `snapshot.Sensor.Value ?? 0`. When a sensor has no reading, the curve sees 0 °C
and drives the fan to its minimum speed — the opposite of fail-safe.

`FanCurve.ApplyAsync` would throw on `null`, but never sees it. If the fallback is changed to propagate
`null`/throw, it would throw every 2 s and stop the daemon loop: neither `FanControlApp.RefreshAsync`
nor `BackgroundDeamon` catches exceptions.

## Proposed fix
- Return `null`/`NaN` for missing readings instead of `0`.
- In `FanCurve`, on an invalid reading, apply a fail-safe speed (e.g. 100 % or a configured value) without throwing.
- Isolate per-curve failures in the refresh loop so one bad sensor cannot stop the daemon.
