# 002 — Full chip update before every fan speed write

- **Area:** Core — `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs:72`
- **Kind:** Idle CPU
- **Priority:** High

## Problem
`UpdateSpeedHandler` calls `snapshot.Hardware.Update()` and then `Control.SetSoftware(speed)`.
`SetSoftware()` does not need fresh readings, so every speed write pays for a full re-read of the chip.

## Proposed fix
Remove the `Update()` call from `UpdateSpeedHandler`.
