# 001 — Hardware updated once per sensor instead of once per tick

- **Area:** Core — `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs:48`, `:93`
- **Kind:** Idle CPU
- **Priority:** High

## Problem
Every fan and temperature refresh handler calls `snapshot.Hardware.Update()` before reading its value.
In LibreHardwareMonitor, `IHardware.Update()` re-reads *every* sensor on that chip, not just the one asked for.

Each tick (every 2 s) the same hardware is therefore updated once per sensor it exposes:

- A motherboard Super I/O chip with 7 fans and 7 temperatures is fully re-read about 14 times per tick.
  Each re-read is dozens of ring-0 driver calls.
- An Intel CPU exposes per-core, Max, Average and "Distance to TjMax" temperatures (20–40 sensors).
  Each triggers a full read of every core, so cost grows with the square of the core count.
- Every GPU temperature triggers a full NVIDIA/AMD driver query.

## Proposed fix
Update each piece of hardware at most once per tick. Keep a per-hardware "last updated" timestamp inside
the provider and skip `Update()` if it ran within a short window (e.g. 250 ms). `IHardwareProvider` stays unchanged.

Estimated effect: 10–30× fewer hardware reads per tick (estimate, to be confirmed by measurement).

## Acceptance
- Count of `Update()` calls per tick equals the number of distinct hardware items refreshed.
- Unit test for the coalescing window.
