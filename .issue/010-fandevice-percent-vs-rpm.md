# 010 — `FanDevice.UpdateSpeed` compares a percentage with RPM

- **Area:** Core — `src/FanControl.Core/Models/FanDevice.cs:93`
- **Kind:** Bug (dead logic)
- **Priority:** Low

## Problem
`UpdateSpeed(speed)` receives a **percentage**, but skips the write if it matches `CurrentSpeed`, which is fan **RPM**.
The check never does anything useful. `FanCurve` already dedupes via `LastAppliedPercentage`.
`MinimumSpeed`/`MaximumSpeed` have the same unit ambiguity.

## Proposed fix
Remove the comparison; clarify the units of `MinimumSpeed`/`MaximumSpeed`.
