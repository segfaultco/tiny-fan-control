# 006 — All hardware groups enabled regardless of use

- **Area:** Core — `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs:16-27`
- **Kind:** Memory
- **Priority:** Medium (measure first)

## Problem
`IsGpuEnabled` makes LibreHardwareMonitor load NVIDIA/AMD driver libraries (likely several MB of working set).
`IsControllerEnabled` scans USB devices (AIO coolers, fan hubs). Both are on even if nothing uses them.

## Proposed fix
Make the groups configurable, or disable a group when no curve or fan uses it. Measure working set with and without each group first.
