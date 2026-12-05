# 002 — Full chip update before every fan speed write

- **Status:** Closed — fixed in `969f1c6`
- **Area:** Core — `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs`
- **Kind:** Idle CPU
- **Priority:** High

## Problem (as found at `05b0ea8`)
`UpdateSpeedHandler` called `snapshot.Hardware.Update()` before `Control.SetSoftware(speed)`.
`SetSoftware()` needs no fresh readings.

## Resolution
The `Update()` call is gone (`LibreHardwareMonitorProvider.cs:79-80`).

## Evidence
Code review only. Idle impact is small because hysteresis makes writes rare; no measurement was recorded.
