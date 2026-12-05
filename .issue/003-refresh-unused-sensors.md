# 003 — Every sensor refreshed every tick, even unused ones

- **Area:** Core / App — `src/FanControl.App/FanControlApp.cs:140-163`, provider enumeration
- **Kind:** Idle CPU
- **Priority:** Medium (changes behaviour — confirm before doing)

## Problem
`RefreshAsync` refreshes all fans and all temperature sensors every 2 s, whether or not a curve uses them
and whether or not a UI client is connected. The UI pulls snapshots on demand.
Even with 001 fixed, an unused GPU still gets a full driver query every 2 s.

The provider also lists derived/duplicate temperatures (e.g. "Distance to TjMax", per-core readings),
roughly doubling the sensor count and the snapshot payload.

## Proposed fix
- Every tick, refresh only sensors bound to a curve.
- Refresh the rest when a snapshot is requested, or on a slower schedule (5–10 s).
- Filter out derived temperatures such as "Distance to TjMax" during enumeration.
