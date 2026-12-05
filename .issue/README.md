# Issues awaiting triage

Findings from the core-layer review (memory and idle CPU), one file per item.
Each file states where the problem is, what it costs, and a proposed fix.

| # | Title | Area | Kind | Priority |
|---|-------|------|------|----------|
| [001](001-hardware-update-per-sensor.md) | Hardware updated once per sensor instead of once per tick | Core | Idle CPU | High |
| [002](002-update-before-set-software.md) | Full chip update before every fan speed write | Core | Idle CPU | High |
| [003](003-refresh-unused-sensors.md) | Every sensor refreshed every tick, even unused ones | Core / App | Idle CPU | Medium |
| [004](004-throttle-equals-timer-period.md) | Throttle interval equals timer period, so ticks get skipped | Core | Correctness | Medium |
| [005](005-fake-parallel-refresh.md) | Refresh loop is not really parallel and is unsafe if it becomes so | App | Idle CPU / Safety | Low |
| [006](006-enabled-hardware-groups.md) | All hardware groups enabled regardless of use | Core | Memory | Medium (measure first) |
| [007](007-visitor-retention-and-double-visit.md) | Visitor tables retained and sub-hardware sensors visited twice | Core | Memory | Low |
| [008](008-service-runtime-config.md) | Service runtime/GC settings not tuned for an idle daemon | Service | Memory | Medium |
| [009](009-missing-reading-reads-as-zero.md) | Missing sensor reading becomes 0 °C and drops fan to minimum | Core | Safety bug | High |
| [010](010-fandevice-percent-vs-rpm.md) | `FanDevice.UpdateSpeed` compares a percentage with RPM | Core | Bug | Low |
| [011](011-fancurve-record-equality.md) | `FanCurve` record equality contradicts its docs | Core | Bug | Low |

Line numbers refer to commit `05b0ea8`.

## Verification loop

[PLAN-verification-loop.md](PLAN-verification-loop.md) describes how each item's claim is measured and
checked before it is closed: instrumentation, a hardware simulation, benchmarks, a process soak, baselines in
`.issue/measurements/`, and `scripts/verify.ps1`. Phase 0 of that plan (baseline capture) comes before any fix.

## Hardware backends

[PLAN-hardware-backends.md](PLAN-hardware-backends.md) plans the move from LibreHardwareMonitor only to pluggable backends
(Lenovo WMI, Dell, handhelds). Its Phase 1 absorbs 001–003, 006 and 010.
