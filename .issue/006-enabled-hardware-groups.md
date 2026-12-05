# 006 — All hardware groups enabled regardless of use

- **Status:** Open
- **Area:** Core — `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs:21-32`
- **Kind:** Memory
- **Priority:** Medium (measure first)

## Problem
`IsGpuEnabled` makes LibreHardwareMonitor load NVIDIA/AMD driver libraries (likely several MB of working set).
`IsControllerEnabled` scans USB devices (AIO coolers, fan hubs). Both stay on even when nothing uses them.

## Changes since the first review
Since `1273d4d`, an unbound GPU is no longer *queried* on idle ticks, so the CPU side of this item mostly went away.
The memory side (loaded libraries, enumerated objects) is unchanged. The startup enumeration still wakes the dGPU once.

## Proposed fix
Make the groups configurable, or disable a group when no curve or fan uses it. First measure private bytes and
working set of the service with and without each group. `PLAN-hardware-backends.md` turns this into `BackendOptions` for LHM.
