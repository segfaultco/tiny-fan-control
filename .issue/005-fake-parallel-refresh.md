# 005 — Refresh loop is not really parallel

- **Status:** Open — thread-safety part mitigated by `969f1c6`
- **Area:** App — `src/FanControl.App/FanControlApp.cs:129-152`
- **Kind:** Idle CPU (allocations)
- **Priority:** Low

## Problem
`RefreshAsync` builds a `List<Task>` and awaits `Task.WhenAll` every tick. All handlers complete synchronously,
so there is no parallelism, only a list and a combined task allocated per tick.

## Changes since the first review
- `UpdateHardware` now takes a lock, so concurrent `IHardware.Update()` calls can no longer race even if a handler
  goes truly async. Only the allocation cost remains.
- `RefreshAsync` now only runs while a client is watching (see 003). Idle ticks use `ApplyCurvesAsync`, which is
  already sequential.

## Proposed fix
Await each refresh sequentially, as `ApplyCurvesAsync` (`:154-162`) already does.
