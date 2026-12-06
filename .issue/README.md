# Issues awaiting triage

Findings from the core-layer review (memory and idle CPU), one file per item.
Each file states where the problem is, what it costs, and a proposed fix.

- **First review:** at `05b0ea8` (items 001–011).
- **Re-review:** at `e19d0e5`, after the Windows performance sweep and the curve-first redesign. It closed 001, 002 and 004,
  partly closed 003 and 011, widened 009, and added 012–014. Line numbers refer to `e19d0e5`.
- **Backend plan Phase 1:** closed 007, 009 and 010.
- **Live device objects:** closed 011 and 014.
- **LHM backend options:** closed 006.
- **Backend plan Phase 2:** closed 003.

## Open

| # | Title | Area | Kind | Priority |
|---|-------|------|------|----------|
| [012](012-minimized-window-keeps-daemon-watched.md) | A minimized main window keeps the daemon in full-refresh mode | WinUI / Service | Idle CPU | Medium |
| [008](008-service-runtime-config.md) | Service runtime/GC settings not tuned for an idle daemon | Service | Memory | Medium |
| [005](005-fake-parallel-refresh.md) | Refresh loop is not really parallel | App | Allocations | Low |
| [013](013-pipe-recreated-per-request.md) | The IPC pipe and its ACL are recreated for every request | Service | Idle CPU | Low |

## Closed

| # | Title | Fixed in | Evidence |
|---|-------|----------|----------|
| [001](001-hardware-update-per-sensor.md) | Hardware updated once per sensor instead of once per tick | `969f1c6` | `fcperf hw` `tick_ms` 9.07 → 5.43 (CPU only, unelevated) |
| [002](002-update-before-set-software.md) | Full chip update before every fan speed write | `969f1c6` | code review |
| [003](003-refresh-unused-sensors.md) | Derived temperatures still enumerated (its watched-refresh part is 012) | Backend plan Phase 2 | `LhmSessionTests.OpenAsync_LeavesOutDistanceToTjMax` |
| [004](004-throttle-equals-timer-period.md) | Throttle interval equals timer period, so ticks get skipped | `056b08d` | `fcperf ticks` `curve_applies_pct` 56 → 100 |
| [007](007-visitor-retention-and-double-visit.md) | Visitor tables retained and sub-hardware sensors visited twice | Backend plan Phase 1 | code review |
| [009](009-missing-reading-reads-as-zero.md) | Missing reading becomes 0 °C, and one failing write stops the daemon | Backend plan Phase 1 | `FanControlAppTests`, `Worker_KeepsTickingWhenACurveFails` |
| [010](010-fandevice-percent-vs-rpm.md) | `FanDevice.UpdateSpeed` compares a percentage with RPM | Backend plan Phase 1 | `FanDeviceTests` |
| [011](011-fancurve-record-equality.md) | Model equality contradicts identity | Live device objects | `AttachFanControllerUseCaseTests` |
| [014](014-curves-hold-stale-fan-copies.md) | Curves keep driving stale `FanDevice` copies after a controller change | Live device objects | `AttachFanControllerAsync_MovesTheCurveToTheNewControllerAndReleasesTheOldOne` |
| [006](006-enabled-hardware-groups.md) | All hardware groups enabled regardless of use | LHM backend options | measured per group, see the issue |

The evidence comes from single cold runs (`benchmarks/README.md`), not from the verification loop, which isn't built yet.

## Plans

- [PLAN-verification-loop.md](PLAN-verification-loop.md): how each item's claim is measured and checked before it is
  closed. Revision 2 builds on the `fcperf` harness that now exists.
- [PLAN-hardware-backends.md](PLAN-hardware-backends.md): the multi-backend architecture. Its Phase 1 absorbs 003, 006 and 010.
