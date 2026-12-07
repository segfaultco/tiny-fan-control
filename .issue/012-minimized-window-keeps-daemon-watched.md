# 012 — A minimized main window keeps the daemon in full-refresh mode

- **Status:** Open (new in the re-review at `e19d0e5`)
- **Area:** WinUI / Service — `src/FanControl.WinUI3/MainWindow.xaml.cs:29-36`, `src/FanControl.WinUI3/Services/FanControlService.cs:107-120`,
  `src/FanControl.Service/Services/ClientActivity.cs:12`
- **Kind:** Idle CPU
- **Priority:** Medium

## Problem
The idle optimization from 003 depends on no client asking for state. The main window takes a polling lease when it is
constructed and releases it only when it is **closed**. Minimizing doesn't release it. While the window exists, the
app polls every 2 s, `ClientActivity.IsWatched` stays true, and every daemon tick does a full `RefreshAsync`.
That includes every GPU temperature, which wakes a sleeping laptop dGPU (≈300 ms per query on the reference machine).

So the daemon only reaches its cheap idle path when the app runs tray-only. A user who minimizes the window instead of
closing it gets the pre-003 cost, plus the client's own polling.

## Proposed fix
- Release the polling lease when the window is minimized or hidden, and take it again when it is restored. This is
  blocked by the known minimize crash (`0xC000027B`); see the `gui --minimize` note in `benchmarks/README.md`.
- Alternatively, have the client tell the daemon what it shows (e.g. "visible" in the request), so the daemon can
  skip display-only reads for a minimized client.

## Verification
`fcperf gui` with the window minimized (once the crash is fixed): the daemon's update count per tick should match
the unwatched case.

## What it costs now
On simulated hardware, a watched service uses 26 Mcycles of CPU per tick and an unwatched one 9 (`fcperf service`, see 013).
That leaves out what real hardware adds: reading this laptop's sleeping GPU takes about 620 ms per tick
(`fcperf idle-tick`). `fancontrol.hardware.updates` counts the reads per chip.

## Left to decide
Does a minimized window count as watching? If not, the fix above still waits for the minimize crash.
