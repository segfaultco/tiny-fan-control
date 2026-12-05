# 005 — Refresh loop is not really parallel and is unsafe if it becomes so

- **Area:** App — `src/FanControl.App/FanControlApp.cs:145-162`
- **Kind:** Idle CPU / thread safety
- **Priority:** Low

## Problem
`RefreshAsync` builds a `List<Task>` and awaits `Task.WhenAll` every tick. All handlers complete synchronously,
so there is no parallelism, only a list and a combined task allocated per tick.
If a handler ever became truly async, concurrent `IHardware.Update()` calls would race —
LibreHardwareMonitor is not thread-safe.

## Proposed fix
Await each refresh sequentially. Simpler, safe, and allocation-free.
