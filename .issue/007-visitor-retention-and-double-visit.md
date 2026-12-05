# 007 — Visitor tables retained and sub-hardware sensors visited twice

- **Area:** Core — `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs:108-164`
- **Kind:** Memory (minor)
- **Priority:** Low

## Problem
- `UpdateVisitor` dictionaries live for the provider's lifetime and duplicate what the handler closures already capture.
- `VisitHardware` calls `subHardware.Accept(this)` (which already visits the sub-hardware's sensors) and then
  visits `subHardware.Sensors` again. `TryAdd` dedupes, but snapshots and key strings are allocated twice.

Only kilobytes at startup — tidy-up, not a real cost.

## Proposed fix
Drop the second sensor loop for sub-hardware; release the visitor after enumeration.
