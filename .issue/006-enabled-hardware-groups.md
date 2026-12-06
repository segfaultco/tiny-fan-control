# 006 — All hardware groups enabled regardless of use

- **Status:** Closed. The groups are `LhmOptions` (`FanControl:Backends:lhm:Motherboard|Cpu|Gpu|Controller` in the service
  configuration), all on by default, as `PLAN-hardware-backends.md` proposed. Measured below.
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

## Measured (i7-10750H, GTX 1650 Ti Optimus, no USB fan controller, unelevated)
One process per configuration, after opening the hardware and one update:

| Groups | Sensors | Open | Private | Working set |
|---|---|---|---|---|
| all (default) | 72 | 1.0–1.5 s | 28.8 MB | 61–63 MB |
| no `Controller` | 72 | 0.5 s | 27.5 MB | 59 MB |
| no `Gpu`, no `Controller` | 39 | 0.16 s | 11.0 MB | 38 MB |

The GPU group costs about 16.5 MB and a dGPU wake at startup, and the controller scan about 1.3–1.7 MB even when it
finds nothing. Neither can be turned off automatically: the GPU group is where GPU temperatures and fans come from, and
the controller group is how desktops with AIO coolers or fan hubs control them. Defaults stay on; a machine that needs
neither can opt out. A "Hardware" settings page that writes these options is Phase 2 of the backend plan.
