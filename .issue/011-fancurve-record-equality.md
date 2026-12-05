# 011 — `FanCurve` record equality contradicts its docs

- **Area:** Core — `src/FanControl.Core/Models/FanCurve.cs:8`, `:26-29`
- **Kind:** Bug
- **Priority:** Low

## Problem
Docs on `Id` say "Equality and hashing are based solely on this value", but `FanCurve` is a `record class`,
so equality and hashing use every field — including the mutable `LastAppliedPercentage`.
A curve stored in a `HashSet`/`Dictionary` changes its hash after being applied.
`FanDevice`, `FanController` and `TemperatureSensor` have the same pattern (records with delegates and mutable state).

## Proposed fix
Override `Equals`/`GetHashCode` to use `Id`, or make these plain classes.
