# 014 — Curves keep driving stale `FanDevice` copies after a controller change

- **Status:** Closed, with 011. A curve holds the live `FanDevice`, so an attached controller takes the curve's next write: the
  curve is released and takes the fan over again on its next tick, and the controller the fan had before goes back to its
  firmware. Saved pairings follow the same one-fan-per-controller rule on startup.
- **Area:** App — `src/FanControl.App/FanControlApp.cs:52-72`, `src/FanControl.App/UseCases/AttachFanControllerUseCase.cs:38-52`
- **Kind:** Bug
- **Priority:** Medium

## Problem
`FanDevice` is immutable, and its controller is changed by making a copy (`existingFan with { FanController = ... }`).
`AttachFanControllerAsync` replaces `Fans` with the new copies but leaves `FanCurves` untouched, so every curve still
holds the **old** `FanDevice` instances:

- Attaching a controller to a fan that a curve already drives has no effect on that curve. The curve keeps writing
  through the old controller, or throws `InvalidOperationException` if the old copy had none.
- With 009, that exception stops the daemon.
- Moving a controller from fan A to fan B leaves A's old copy in the curve still bound to the moved controller.
  Two fans' curves can then write to the same controller.
- `RefreshAsync` refreshes the new copies, while the curves' copies keep stale `CurrentSpeed` values.

Startup is not affected today: `ConfigureHardwareUseCase` returns the same instance for fans that already have a controller.

## Proposed fix
After `AttachFanControllerAsync`, rebind curves to the new fan instances, e.g. `curve.WithFans(...)` by id. The
alternative is one live object per fan whose controller can change (see 011).

## Verification
App test: save a curve on fan A, attach controller C to A, apply. C receives the write, and no exception is thrown.
