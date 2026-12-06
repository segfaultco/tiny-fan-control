# 011 — Model equality contradicts identity

- **Status:** Closed. `FanCurve` was fixed in `e19d0e5`. `FanDevice`, `FanController` and `TemperatureSensor` are now plain classes:
  one live object per device, so reference equality is identity (with 014).
- **Area:** Core — `src/FanControl.Core/Models/FanDevice.cs:6`, `FanController.cs:6`, `TemperatureSensor.cs:8`
- **Kind:** Bug (latent)
- **Priority:** Low

## Problem (as found at `05b0ea8`)
`FanCurve` was a `record class`, so equality and hashing used every field, including mutable runtime state.

## What was fixed
`FanCurve` is now a plain class with `Id`-only `Equals`/`GetHashCode` (`FanCurve.cs:258-262`).

## Still open
`FanDevice`, `FanController` and `TemperatureSensor` are still records. Their equality includes delegates and mutable
state (`CurrentSpeed`, `CurrentTemperature`). No current code puts them in a hash set or compares them by value, so
this is latent.

`FanDevice` copies are made with `with { FanController = ... }` in three places (`AttachFanControllerUseCase`,
`ConfigureHardwareUseCase`, `FanControlAppPersister`). Turning it into a class needs an explicit copy method, and those
copies are the root of **014**.

## Proposed fix
Give the three models `Id`-only equality. Decide together with 014 whether `FanDevice` should stay immutable-with-copies
or become one live object per fan.
