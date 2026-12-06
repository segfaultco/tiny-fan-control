# 010 — `FanDevice.UpdateSpeed` compares a percentage with RPM

- **Status:** Closed — fixed by Phase 1 of [the backend plan](PLAN-hardware-backends.md): the percent-vs-RPM comparison is gone;
  `MinimumSpeed`/`MaximumSpeed` are documented as percent.
- **Area:** Core — `src/FanControl.Core/Models/FanDevice.cs:92-107`
- **Kind:** Bug (dead logic)
- **Priority:** Low

## Problem
`UpdateSpeed(speed)` receives a **percentage**, but skips the write if it matches `CurrentSpeed`, which is fan
**RPM** (`:103`). The check never does anything useful, and `FanCurve` already dedupes via `LastAppliedPercentage`.
`MinimumSpeed`/`MaximumSpeed` (`:98-101`) have the same unit ambiguity.

Since `1273d4d`, `CurrentSpeed` is also stale on idle ticks (fans are only read while a client watches).

## Proposed fix
Remove the comparison and state the units of `MinimumSpeed`/`MaximumSpeed`. `PLAN-hardware-backends.md` Phase 1 absorbs this.
