# 007 — Visitor tables retained and sub-hardware sensors visited twice

- **Status:** Closed — fixed by Phase 1 of [the backend plan](PLAN-hardware-backends.md): the LHM session walks the hardware tree directly and keeps no visitor tables.
- **Area:** Core — `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs:154-210`
- **Kind:** Memory (minor)
- **Priority:** Low

## Problem
- `UpdateVisitor`'s dictionaries live for the provider's lifetime and duplicate what the handler closures already capture.
- `VisitHardware` (`:169-186`) calls `subHardware.Accept(this)`, which already visits the sub-hardware's sensors, and then
  visits `subHardware.Sensors` again. `TryAdd` dedupes, but snapshots and key strings are allocated twice.

It costs only kilobytes at startup, so this is a tidy-up rather than a real cost.

## Proposed fix
Drop the second sensor loop for sub-hardware, and release the visitor after enumeration.
