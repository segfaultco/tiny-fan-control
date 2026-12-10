# Plan — Multiple hardware backends (LHM, Lenovo, Dell, handhelds)

**Status:** Phases 1 and 2 implemented. Phase 3 built for the handhelds but never run on one; its Legion laptop half not
started. Phase 4 built and tested on an XPS 15 9500; its Alienware half, and Phase 5, not started.

Phase 4 added `FanControl.Hardware.Dell`, with one backend, `dell-wmi` ([hw/dell.md](hw/dell.md)): fan levels, temperatures
and thermal modes. Where it differs from the plan below:
- **No driver.** The firmware takes the SMM fan commands through WMI, so `dell-smm` needn't wait for Phase 5.
- **No `dell-bios`.** The thermal modes come from the same firmware, not from Dell's BIOS settings.
- **All fans or none.** The BIOS gives up both fans together, so a fan left on Auto while the other is driven runs at its
  highest level.
- **Supported on the XPS 15 9500.** Any other Dell is `Experimental`.

Phase 3 added `FanControl.Hardware.Lenovo` and `FanControl.Hardware.Asus`, from the protocols in [hw/handhelds.md](hw/handhelds.md):
- **`lenovo-wmi`.** Legion Go: fan speed, CPU temperature, thermal modes and the fan table (BIOS 29 or later). Legion
  Go S: readings and modes only.
- **`asus-atk`.** ROG Ally and Ally X: both fans' speeds and curves, CPU temperature and thermal modes.
- **Off by default.** On the right machine the probe says `Experimental` and the backend stays closed until
  `FanControl:Backends:<id>:Experimental` is true.
- **Tests** run the backend contract on fakes written from the documentation. There are no recordings from a device.
- **Dropped tables.** Firmware drops an uploaded table without saying so, on any mode change. `FirmwareCurveStrategy`
  uploads again every 30 s; until then the fan runs the firmware's own curve.
- **Minimum speed per step** (`FirmwareCurveShape.MinPercents`), so that a low curve can't overheat a handheld.
- **Release.** Writing a thermal mode is the only way back to automatic control, so a file marks that a fan may be
  driven. A start without the mark writes nothing.

What to know before trying it on a device:
- **The Ally can't tell its mode.** Handing a fan back selects the profile last chosen in this app, or Performance. A
  mode set in Armoury Crate is lost then.
- **Releasing one Ally fan resets both.** The other gets its curve back within 30 s.
- **No conflict detection.** Close Legion Space or Armoury Crate first: they write the same fans.
- **Acquiring a Legion Go doesn't switch it to Custom,** unlike §4.2 below, because Custom raises the power limit.

Phase 2 added:
- **Controller kinds.** `DutyController`, `LevelController`, `FirmwareCurveController` and `BoostController` form a closed
  hierarchy under `FanController`, with `AcquireAsync`/`ReleaseAsync`. Writes are refused until a controller is
  acquired. A release without a handler drives the fan to its maximum.
- **Thermal profiles.** `ThermalProfileControl` is on every session. The selected profile is one per machine; it is
  selected again on start and resume, and never released.
- **Planner and strategies.** `ControlPlanner` makes one strategy per (curve, fan):
  - `DutyStrategy` and `BoostStrategy` for duty and boost;
  - `QuantizedStrategy` for levels, with a band of 20 % of each gap around the midpoint and a 10 s dwell before
    stepping down;
  - `FirmwareCurveStrategy`, which uploads `FirmwareCurveShape.Resample(curve)` only when the table differs from the
    one on the controller (on a curve change, on acquire and after resume) or is 30 s old (Phase 3). An upload is
    verified by read-back when the backend can read the table back.
  Fail-safe stays per curve.
- **Use cases.** `SetFanModeAsync(fanId, Auto|Curve)` and `SetThermalProfileAsync`, persisted in state schema 3
  (`fanModes`, `thermalProfileId`); v1 and v2 files still load. Deleting a curve releases its fans.
- **Lifecycle.** `PowerAwareServiceLifetime` (service) hands suspend and resume to `PowerEvents`, which calls the
  app's `SuspendAsync` (release everything; ticks stop) and `ResumeAsync` (reselect the profile, apply at once). A
  suspend is waited for up to 2 s.
- **Sim backend.**
  - The sim backend has every kind and profiles. Its firmware refuses writes while it runs a fan, and a disposed
    session does no I/O.
  - `FanControl:Backends:sim:Enabled=true` replaces the real backends with `SimulatedBackend.CreateShowcase()` and
    saves to `fan-control-state.simulation.json`. It is off by default.
  - The contract suite covers acquire-before-write, Auto after a release (also after a crashed session),
    disposed sessions, profiles and missing readings. It runs on sim and on the fake LHM tree.
- **IPC.** Protocol version 2:
  - every connection opens with a `Hello`; a stale service fails with "reinstall the service from the same release";
  - snapshot v2 carries backends, each fan's control, mode and applied output, and the profiles;
  - `SetFanMode` and `SetThermalProfile`;
  - the CLI `list` shows capabilities and backends, and adds `fan-mode` and `profile`.
- **WinUI.** Free-form editor for every fan (decision 5):
  - the chart overlays the levels staircase or the resampled firmware table, and titles a boost curve's axis "Boost
    over auto" with its limit marked;
  - each fan chip shows what the fan was last set to ("53%", "Medium", "+20%", "Table 20–100%" or "Auto"), and its
    menu switches the fan between Auto and the curve, or removes it;
  - the fan page shows the control kind and output, and says a fan with no curve runs on its firmware;
  - a thermal profile picker in the sidebar, and a read-only Hardware page;
  - `--demo` has every kind, an Auto fan, three profiles and two backends.
- **Issue 003.** The LHM backend drops "Distance to TjMax".
- **Allocations.** `fcperf sim-tick` measures 0 B per warm tick while driving every kind.

Simplified on purpose:
- **No `Reading<T>`.** A missing reading is still `null`, and every consumer already treats `null` as missing; the
  contract suite pins that. Only a backend that reports staleness or errors per reading would need more.
- **Read-only Hardware page.** Backends are chosen in the service's `appsettings.json`. Writing it needs
  administrator rights and a service restart, which the unelevated app can't do safely.
- **No sensor lock.** The editor doesn't lock the sensor picker for a firmware fan bound to a sensor. Saving such a
  curve on another sensor is rejected by the service (`SaveFanCurveUseCase`) with a clear message.
- **First overlay only.** A curve whose fans need different overlays shows the first (firmware, else levels), and the
  caption says how many more there are. Boost limits are the exception: each distinct limit gets its own line.
- **Midpoint staircase.** The levels preview switches at each midpoint, the centre of `QuantizedStrategy`'s band.
  The band and the dwell only delay a switch, so they aren't drawn.
- **No conflicts.** Conflict detection waits until a vendor backend has run on a device. Phase 3's backends match the
  machines they know from its BIOS strings.

Where Phase 1 is simpler than the design below, on purpose, until a backend needs more:
- Fans, controllers and sensors are still `FanDevice`, `FanController` and `TemperatureSensor`. A missing reading is
  `null` (see above).
- `BackendProbe` has `Supported`/`Unsupported` and no priority. `Probe()` takes no `MachineIdentity`; a
  backend that needs it reads it. Fans have no `PhysicalKey`: no fan has two backends yet.
- `IHardwareSession` is `IDisposable`: every planned backend closes its handles synchronously.
- No per-session scheduler: the tick loop is the only caller that touches the hardware.
- The service registers backends with `AddHardwareBackends(configuration)`; a backend's options come from
  `FanControl:Backends:<id>` (LHM: which hardware groups to open, issue 006).
- Fail-safe (decision 6): the proposed release to Auto is implemented.
**Diagrams:** [PLAN-hardware-backends.html](PLAN-hardware-backends.html) (project references, interface map, runtime sequence).
**Goal:** LibreHardwareMonitor (LHM) becomes one backend among several. The daemon can then read and control
fans on Lenovo laptops (Legion/LOQ/IdeaPad, later ThinkPad), handhelds (Legion Go first) and Dell laptops
(Alienware/G-series, then Latitude/XPS/Precision), and still runs desktops through LHM.

Line numbers refer to commit `028bd8c`.

## 1. What ties the code to LHM today

| Where | Coupling |
|---|---|
| `FanControl.Core.csproj` | Core references `LibreHardwareMonitorLib` directly. Every consumer gets it. |
| `Core/Abstractions/IHardwareProvider.cs` | Three flat lists. No probe ("does this machine have it?"), no per-tick update, no lifecycle, no capabilities. |
| `Core/Models/FanController.cs`, `FanDevice.cs` | Control means "set a float". Nothing says whether the float is a duty %, a level or something else. `MinimumSpeed`/`MaximumSpeed` have no stated unit (issue 010). |
| `App/UseCases/ConfigureHardwareUseCase.cs:634` | Pairs fan ↔ controller with LHM's identifier format (`/fan/` → `/control/`). |
| `App/Persistence/FanControlAppPersister.cs` | Persists raw LHM identifiers with no backend and no schema version. |
| `App/FanControlApp.cs:141` | The tick calls each device's refresh delegate, and each delegate calls `Hardware.Update()` (issues 001, 002, 003). |
| `FanControlApp.StopAsync` | Persists state but never hands fans back to firmware. LHM's `Computer.Close()` happens to restore defaults; a laptop EC won't. |
| `Ipc/Messages/CurrentSnapshotMessage.cs` | Fans carry only `IsControllable`. The binary protocol has no version field. |
| `Service/Program.cs:723`, `CLI/Program.cs:1139` | Both hard-wire `LibreHardwareMonitorProvider`. |

The current model assumes **the host computes a duty % every tick and writes it**. That holds for desktop Super I/O
and GPUs. It is often false on laptops and handhelds.

## 2. How the target hardware is controlled

Facts below come from public reverse-engineering work: Lenovo Legion Toolkit, HandheldCompanion, G-Helper,
DellFanManagement / i8kutils, the Linux `lenovo-wmi-*`, `dell-smm-hwmon`, `alienware-wmi` and `thinkpad_acpi` drivers, and NBFC.
Each gets confirmed on a real device during its phase spike (§8); generations differ.

| Family | Interface | Driver needed? | Reads | Control model |
|---|---|---|---|---|
| Desktop (today) | LHM: Super I/O, GPU APIs, USB controllers | LHM's own | temps, RPM | **Duty %**, continuous, per fan |
| Lenovo Legion / LOQ (Gen 6+) | WMI `root\WMI`: `LENOVO_GAMEZONE_DATA`, `LENOVO_FAN_METHOD` (`Fan_Set_Table`, `Fan_Set_FullSpeed`), `LENOVO_FAN_TABLE_DATA`, `LENOVO_OTHER_METHOD` | No | CPU/GPU temp, fan RPM | **Firmware curve**: a fixed-length table (≈10 steps) on firmware-chosen temperature steps, active only in *Custom* power mode. Plus a **full-speed toggle** and **power modes** (Quiet/Balanced/Performance/Custom). |
| Lenovo Legion Go / Go S | Same WMI family (`LENOVO_FAN_METHOD`) | No | temps, RPM | **Firmware curve** + full-speed toggle |
| Lenovo IdeaPad / Yoga | WMI / ACPI | No | limited | **Profiles only** in most cases |
| Lenovo ThinkPad | Embedded controller (EC): fan level register `0x2F`, RPM `0x84/85`, temps `0x78–7F` | **Yes**, EC port I/O | temps, RPM | **Levels** 0–7 + *auto* + *full speed (disengaged)* |
| Dell Alienware / G-series | WMI `AWCCWmiMethodFunction` (WMAX) | No | temps, RPM | **Thermal modes** + per-fan **boost** (%) on top of the firmware curve |
| Dell Latitude / XPS / Precision | BIOS WMI `root\dcim\sysman\biosattributes` (`ThermalManagement`) | No | — (temps via LHM) | **Profiles only** (Optimized/Cool/Quiet/Ultra Performance). Blocked if a BIOS admin password is set. |
| Dell (most models, SMM) | SMI via I/O port `0xB2` (`i8k` commands: get/set fan level, RPM, temp, disable/enable BIOS fan control) | **Yes** | temps, RPM | **Levels** 0–2 (some 0–3). On many models the BIOS takes control back after a few seconds unless auto control is disabled. |
| ASUS ROG Ally / Ally X | `\\.\ATKACPI` device ioctl (DEVS) | No | temps, RPM | **Firmware curve**, 8 points per fan (CPU/GPU), reset by mode changes |
| AYANEO, GPD, OneXPlayer, MSI Claw | Per-model EC registers | **Yes** (EC) | temps, RPM | **Duty %** or **levels**, with a "manual enable" register |

So a backend needs to describe **five control models**:

1. **Duty**: write 0–100 % (LHM; some handheld ECs).
2. **Levels**: write one of N discrete steps (ThinkPad, Dell SMM).
3. **Firmware curve**: upload a table once and the EC runs it (Legion, Legion Go, ROG Ally). The host doesn't loop, and the sensor and temperature steps may be fixed.
4. **Boost / full speed**: an override layered on firmware control (Alienware boost, Legion full speed).
5. **Thermal profile**: pick a vendor mode. Often the only control on business laptops.

Every family also has an **Auto** state (firmware in charge). That is the safe state to fall back to.

## 3. Design principles

1. **Core has no vendor dependency.** Backends live in their own assemblies. Core and App only see the capability model.
2. **Firmware interfaces first, raw EC last.** WMI and ACPI-ioctl backends need no extra driver and can't write to the wrong register. EC/SMM backends come later, behind a model allowlist and an "experimental" flag.
3. **Capabilities, not booleans.** Each fan states what it can do. Curves, the UI and IPC adapt to that instead of assuming duty %.
4. **One hardware update per backend per tick.** The backend owns its refresh, and devices read cached values. This settles 001, 002 and 003 by construction.
5. **Always hand control back.** Every write path has a matching release to Auto, used on stop, on failure and before re-acquiring after a crash or resume.
6. **The user's intent is stored and the hardware plan is derived from it.** A persisted curve (sensor + points) is what the user asked for. How it reaches the fan (host loop, quantized levels, firmware table) is computed from the fan's capabilities at runtime.
7. **Backends are compiled in, not loaded from disk.** The service runs as LocalSystem, so loading DLLs from a plugin folder would be a privilege-escalation path. Registration is static, through DI extension methods.

## 4. Target architecture

```
                 ┌───────────────── FanControl.Service (composition) ─────────────────┐
                 │ AddHardwareBackends(cfg, b => b.AddLhm().AddLenovo().AddDell()…)   │
                 └───────────────────────────────┬────────────────────────────────────┘
FanControl.App   │ FanControlApp ─ tick ─► HardwareRuntime ─► ControlPlanner ─► IFanControlStrategy
                 │                              │                          (HostLoop / Quantized / FirmwareCurve)
FanControl.Core  │ capability model · readings · FanCurve (intent) · IHardwareBackend / IHardwareSession
                 └──────────────┬──────────────┬──────────────┬──────────────┬─────────────┐
                 Hardware.Lhm   Hardware.Lenovo Hardware.Dell  Hardware.Handheld  Simulation
                        └──────────────┴──── Hardware.Platform (WMI, SMBIOS, ioctl, IEcPort, conflicts) ─┘
```

### 4.1 Backend contract (Core)

```csharp
public interface IHardwareBackend
{
    string Id { get; }                                   // "lhm", "lenovo-wmi", "dell-awcc", "dell-smm", "asus-atk", "sim"
    BackendProbe Probe(MachineIdentity machine);         // cheap, no side effects, no writes
    Task<IHardwareSession> OpenAsync(BackendOptions options, CancellationToken ct);
}

public sealed record BackendProbe(ProbeResult Result, int Priority, string Reason);
// ProbeResult: Supported | Unsupported | NeedsDriver | NeedsElevation | Experimental (supported, not on the allowlist)

public interface IHardwareSession : IAsyncDisposable
{
    IReadOnlyList<TemperatureChannel> Temperatures { get; }
    IReadOnlyList<FanChannel> Fans { get; }              // tach and actuator already paired by the backend
    IReadOnlyList<ThermalProfileControl> Profiles { get; }
    ValueTask UpdateAsync(ReadScope scope, CancellationToken ct);  // one hardware read per tick; scope = bound channels
    ValueTask ReleaseAllAsync(CancellationToken ct);     // every fan back to firmware Auto
}
```

- `MachineIdentity` comes from SMBIOS: manufacturer, product, board, BIOS version and EC version. `Hardware.Platform` reads it once. Probes and allowlists key on it.
- `FanChannel` = `Id`, `Name`, `Reading<float> Rpm`, `FanActuator? Actuator`, `string? PhysicalKey` (used for de-duplication, §4.4).
- `Reading<T>` = `Value?`, `Timestamp`, `Status` (`Ok` / `Missing` / `Stale` / `Error`). It replaces the current `?? 0` (issue 009).
- **Actuators** (closed hierarchy, so a `switch` over them is exhaustive):

```csharp
public abstract record FanActuator
{
    public ControlMode Mode { get; }                     // Auto | Manual | Boost
    public abstract ValueTask AcquireAsync(CancellationToken ct);   // e.g. switch Legion to Custom, disable Dell BIOS control
    public abstract ValueTask ReleaseAsync(CancellationToken ct);   // back to Auto
}
public sealed record DutyActuator(float MinPercent, float MaxPercent, float StepPercent) : FanActuator  // SetDutyAsync(float)
public sealed record LevelActuator(IReadOnlyList<FanLevel> Levels) : FanActuator                       // SetLevelAsync(int); FanLevel(Index, Label, ApproxPercent)
public sealed record FirmwareCurveActuator(FirmwareCurveShape Shape) : FanActuator                     // UploadAsync(FirmwareCurveTable)
public sealed record BoostActuator(float MaxBoostPercent) : FanActuator                                // SetBoostAsync(float)
// FirmwareCurveShape: PointCount, fixed temperature steps (or a range), output unit (percent | level | rpm), bound sensor id (or null if free)
```

### 4.2 Control strategies (App)

`ControlPlanner` turns each persisted `FanCurve` (intent) plus the fan's actuator into a strategy:

| Actuator | Strategy | Behaviour |
|---|---|---|
| `Duty` | `DutyStrategy` | Today's `FanCurve.ApplyAsync`: interpolate, apply hysteresis, write the duty. Where the hardware reports the duty it runs, it compares it with the duty written and writes again when a write was lost: on the tick after a takeover, every 10 s, and every tick that reads the fan's chip anyway. A fan that still runs another duty after it was written again is marked degraded; clients show what it runs, and the user decides (e.g. Auto). |
| `Levels` | `QuantizedStrategy` | Host loop, then map % to a level with a hysteresis band at each boundary and a minimum dwell time, so the fan doesn't flap between two levels. Dell SMM re-asserts the level each tick where the BIOS takes control back. |
| `FirmwareCurve` | `FirmwareCurveStrategy` | Resample the user's curve onto the shape's temperature steps, enforce monotonic output and clamp to limits, then upload. The upload runs only when the curve changes, on acquire and after resume. Read-back verifies it. The tick only reads values. |
| `Boost` | `BoostStrategy` | The curve output is the boost on top of firmware control. The UI labels it as boost. |

Fail-safe (extends 009): when a reading is `Missing`/`Stale` past a limit or a write throws, the fan is **released to Auto** if
the actuator supports it, otherwise driven to its maximum. Each curve fails on its own; the tick loop never dies.

Thermal profiles are not fan curves. They get their own small use case (`SetThermalProfileUseCase`), and the UI shows them
as a picker. A Legion firmware curve needs the *Custom* profile, so `AcquireAsync` switches to it, and the UI shows that a
curve overrides the profile.

### 4.3 Runtime, tick and lifecycle

- **`HardwareRuntime`** (App, new) owns the open sessions, a **single-threaded scheduler per session** (WMI and port
  I/O get serialised, which removes the LHM concurrency risk raised in the verification plan) and the release-on-exit logic.
- **Startup:** read `MachineIdentity` → probe every registered backend → apply config overrides
  (`FanControl:Backends:<id>:Enabled|Experimental`) → open sessions → **`ReleaseAllAsync` first** (puts hardware in a known
  state after a crash) → rehydrate state → plan → acquire.
- **Tick:** `UpdateAsync(scope)` once per session (scope = channels bound to a curve, plus everything every N seconds for the
  snapshot), then run the strategies, then write.
- **Stop:** run each strategy's release, then `ReleaseAllAsync`, then persist. This needs a change to `FanControlApp.StopAsync` and `BackgroundDaemon`'s `finally`.
- **Power events:** firmware usually resets on resume. The service subscribes to suspend/resume
  (`RegisterSuspendResumeNotification`, or the service host's power event): it releases on suspend, then re-acquires and re-uploads on resume.
- **Crash:** set the Windows service recovery action to restart. The startup release covers the gap. For EC backends whose firmware never
  takes control back (ThinkPad manual levels), the allowlist entry must declare `RequiresWatchdog`, and those models stay experimental until a watchdog design exists.
- **Vendor app conflicts:** `Hardware.Platform` detects Lenovo Vantage / Legion Space, Alienware Command Center, Armoury Crate
  and Dell Power Manager. The backend reports `Conflict` in the snapshot, the UI warns, and Manual is not acquired until the user confirms.

### 4.4 Identity, de-duplication and persistence

- **IDs become `backendId:localId`**, for example `lhm:/lpc/nct6798d/0/fan/0`, `lenovo-wmi:fan/1`, `dell-smm:fan/0`.
- **One writer per physical fan.** If two backends report the same `PhysicalKey`, the higher-priority backend's actuator wins. The other is shown read-only or hidden. Users can override this in config.
- **Mixed sessions are normal.** On a Legion, temperatures come from LHM (per-core, GPU hotspot) and fans from `lenovo-wmi`.
  Curves bind by ID, so a curve can mix backends, except a `FirmwareCurveActuator` with a bound sensor. There the UI locks the sensor to the firmware's.
- **State file v2:** add `schemaVersion: 2`. Unprefixed IDs migrate to `lhm:`. Add a per-fan `mode` (`auto` | `curve`) and the selected thermal profile. A v1 file still loads; it is only rewritten as v2.
- **Fan ↔ controller pairing** moves out of `ConfigureHardwareUseCase` and into the backends (LHM keeps its `/fan/`→`/control/` rule internally).
  Nothing else sets a pairing, and none is saved.

### 4.5 IPC and UI

- **Protocol:** add a `Hello { protocolVersion }` message and a version check. Bump the snapshot. The UI and service ship together, but a stale
  service left installed must fail with a clear message instead of misreading bytes.
- **Snapshot additions:** `backends[]` (id, probe result, reason, conflict), and per fan: `backendId`, `control`
  (`kind`, `min/max/step`, `levels[]`, `firmwareShape`), `mode`, `appliedOutput` (level label or %). Plus `profiles[]` and `activeProfile`.
- **New messages:** `SetFanMode(fanId, auto|curve)`, `SetThermalProfile(profileId)`.
- **WinUI curve editor variants** in `FanDetailView` / `CurveChart`:
  - Duty: current editor.
  - Levels: the same editor, with output bands drawn as steps plus the quantized preview.
  - Firmware curve: fixed temperature columns with draggable values only, sensor picker locked when the firmware binds it, plus "Upload".
  - Boost: the y-axis is labelled "boost over auto".
  - Profile-only machines: no curve editor; show a profile card.
- A **"Hardware" settings page** lists backends, probe results and conflicts, with an "Enable experimental backend" toggle that writes the service config.

## 5. Project layout

| Project | Contents | References |
|---|---|---|
| `FanControl.Core` | Capability model, `Reading<T>`, `FanCurve` intent, backend contracts. **Drops `LibreHardwareMonitorLib`.** | — |
| `FanControl.Hardware.Platform` | `IWmiClient` (System.Management wrapper with recording and replay), `ISmbiosReader`, `IAcpiDevice` (DeviceIoControl), `IEcPort` / `ISmiPort` (driver-backed, §7), `ConflictDetector`, `ModelAllowlist` (embedded JSON) | — (OS only; backends map its SMBIOS data to `MachineIdentity`) |
| `FanControl.Hardware.Lhm` | Today's provider, moved. Takes `IComputer` (test seam from the verification plan). | Core, LHM |
| `FanControl.Hardware.Lenovo` | `lenovo-wmi` (Legion/LOQ/Legion Go: curves, full speed, power modes), later `lenovo-thinkpad-ec` | Core, Platform |
| `FanControl.Hardware.Dell` | `dell-awcc` (Alienware/G), `dell-bios` (thermal profile), later `dell-smm` | Core, Platform |
| `FanControl.Hardware.Handheld` | `asus-atk` (ROG Ally), later EC handhelds. Split per vendor if it grows. | Core, Platform |
| `FanControl.Simulation` | From the verification plan. Also registers a `sim` backend that covers every actuator kind, so the UI can be built without the hardware. | Core, Lhm |
| `tests/FanControl.Hardware.Contract.Tests` | `BackendContractTests<TFixture>`, run against each backend's fake (§6) | all backends |

`FanControl.App` references only Core. The service references the backends and composes them. WinUI and the CLI reference neither; they talk IPC only.

## 6. Testing

- **Contract suite:** every backend fixture must pass these checks:
  - Probe has no side effects (the fake records zero writes).
  - IDs are stable across two opens.
  - `UpdateAsync` does at most one hardware read per device group.
  - Nothing is written before `AcquireAsync`.
  - After `ReleaseAllAsync`, every fan is in Auto.
  - A disposed session does no I/O.
  - `Missing` readings never come back as 0.
- **WMI record and replay:** `IWmiClient` has a recording decorator (`--FanControl:Hardware:RecordWmi=<dir>`).
  Recordings from real devices are committed as fixtures (`tests/fixtures/wmi/legion-16irx9/…`), with serial numbers scrubbed. Backends run their tests on the replays.
- **Fake EC and SMI:** a register map with a write log. Tests assert the exact register writes and that release restores the original values.
- **Strategy tests:** quantization hysteresis and dwell time, firmware resampling (monotonic, endpoints kept, clamped), fail-safe to Auto.
- **Hardware tests:** the opt-in `FanControl.Hardware.Tests` from the verification plan gains one read-only test class per backend.
  Each phase adds a short **supervised manual checklist**: acquire, curve, sleep/resume, service kill, reboot, uninstall. Every item must end in Auto.

## 7. Low-level access (drivers)

Phases 1–4 need **no new driver**: LHM brings its own, and Lenovo WMI, Alienware WMI, Dell BIOS WMI and ATKACPI are firmware interfaces.

ThinkPad, Dell SMM and the EC handhelds need ring-0 port I/O:
- **WinRing0 is out.** It is on Microsoft's vulnerable-driver blocklist and Defender flags it.
- **Candidate: PawnIO.** It is signed, open-source and module-based, and LHM is moving to it. Check that it
  exposes EC and SMI access we can use, its licence, and whether custom modules need the maintainer's signing.
- **Fallback:** ship these backends read-only (through ACPI/WMI where available) until a driver path is settled.

`IEcPort`/`ISmiPort` hide the choice, so the backends don't change when the driver does.

## 8. Phases

Each phase is a series of small PRs and ends with its exit criteria met.

### Phase 0: prerequisites (overlaps with `PLAN-verification-loop.md` Phase 0)
- Seams (`TimeProvider`, LHM `IComputer` constructor), metrics and the Simulation project, as already planned.
- Fix **009** (fail-safe, per-curve isolation) and **011** first. The new strategies build on both.
- **Exit:** baseline captured, tick loop survives a throwing curve.

### Phase 1: contracts and LHM port (no behaviour change)
1. Add the capability model, `Reading<T>` and backend contracts to Core.
2. Create `Hardware.Lhm` and move the provider there behind `IHardwareBackend`. Drop the LHM reference from Core.
3. Add `HardwareRuntime` with one `UpdateAsync` per session per tick. This is where 001/002/003 close; verify them with the verification loop.
4. Prefix IDs, add state schema v2 and migration, and move pairing into the backend.
5. Add the `sim` backend and the contract suite.
- **Exit:** all existing tests green. A v1 state file loads and binds the same fans. Soak numbers are no worse than the baseline (better for 001).

### Phase 2: control strategies, lifecycle, IPC, UI
1. Add `ControlPlanner` and the four strategies, plus release-on-stop, startup release and suspend/resume handling.
2. Add the protocol `Hello`/version and the snapshot v2. Add `SetFanMode`, `SetThermalProfile`, and the CLI `list` output with capabilities.
3. WinUI: the editor variants and the Hardware page, driven by the `sim` backend (which has every actuator kind).
- **Exit:** every actuator kind works end to end on `sim`. Killing the service leaves every simulated fan in Auto after restart.

### Phase 3: Lenovo WMI (Legion/LOQ laptops + Legion Go)
1. **Spike** on the user's device: record the WMI classes and methods, fan table layout, temperature steps, power-mode IDs and generation differences. Write the findings in `.issue/hw/lenovo.md`.
2. Build the `lenovo-wmi` backend:
   - Reads: CPU/GPU temp, fan RPM.
   - Controls: `FirmwareCurveActuator` per fan, `BoostActuator` (full speed), profiles.
3. Add the allowlist entries for verified models. Other Legion-family machines show as `Experimental`.
- **Exit:** supervised checklist passes on the device; replay fixtures committed.

### Phase 4: Dell
1. Spike: Alienware/G (AWCC WMI) and one business model (BIOS WMI).
2. Build `dell-awcc` (temps, RPM, boost per fan, thermal modes) and `dell-bios` (thermal profile only, with a clear error when a BIOS password blocks it).
- **Exit:** same as Phase 3.

### Phase 5: driver-backed backends (after the §7 decision)
- `dell-smm` (levels 0–2/3; it re-asserts or disables BIOS control per model).
- `lenovo-thinkpad-ec` (levels 0–7 / auto / disengaged; `RequiresWatchdog`).
- EC handhelds (AYANEO/GPD/OneXPlayer/MSI Claw), one allowlist entry and register map per model.
- `asus-atk` (ROG Ally) needs no driver and can move up to Phase 3–4 if an Ally is in scope.
- **Exit:** each backend ships `Experimental` until it passes the checklist on real hardware.

## 9. Risks

- **Overheating or a stuck fan** from a wrong write. Mitigations:
  - Firmware interfaces come first.
  - EC/SMM backends run only on allowlisted models.
  - Release on every exit path, and release at startup.
  - Fail-safe to Auto.
  - Never write below the actuator's declared minimum.
- **Generation drift.** Lenovo and Dell change WMI and EC behaviour between generations. Allowlist on SMBIOS product and BIOS/EC version ranges. Unknown versions are `Experimental`, never silently trusted.
- **Firmware fights back.** Vendor services re-apply their own modes, and some BIOSes reclaim the fan. Detect conflicts, verify with read-back after each upload, and record re-assert needs per model.
- **Firmware curve fidelity.** Resampling a free curve onto 8–10 fixed steps loses shape. Show the resampled curve in the editor, not the drawn one.
- **Licences.** LLT, HandheldCompanion, G-Helper and NBFC are GPL-family (check each). Use them only as protocol documentation; don't copy code or config data into this repo unless the licence allows it. LHM (MPL-2.0) stays a package dependency.
- **Scope creep.** RGB, battery charge limits and TDP are out of scope, even though the same WMI classes expose them.
- **Interaction with the `.issue` fixes.** 001–003 and 010 are absorbed by Phase 1. 006 becomes `BackendOptions` for LHM. Don't fix them twice: land Phase 0, then fold the rest into Phase 1.

## Decisions (answered 2026-12-06)

1. **Test hardware.** Only this laptop, a Dell XPS 15 9500 (i7-10750H, GTX 1650 Ti). It can test the XPS half of Phase 4.
   There is no handheld, Lenovo laptop or Alienware, so the rest of Phases 3 and 4 is built from the protocols
   open-source projects document (reference only, see §9 on licences), tested on fakes, and ships `Experimental` until
   someone tests it on a device.
2. **Handheld scope.** Legion Go and ROG Ally. `asus-atk` (ATKACPI, no driver) moves up next to Phase 3. EC handhelds are
   out until decision 3's spike lands.
3. **Driver strategy.** Spike PawnIO first (EC and SMI access, licence, module signing). EC/SMM backends wait for it.
4. **Thermal profiles.** In scope: `ThermalProfileControl`, `SetThermalProfile`, and a profile card/picker in the UI.
5. **Firmware-curve UX.** The editor stays free-form for every fan. For a firmware-curve fan it overlays the resampled
   fixed-step curve that will be uploaded, so the user sees exactly what the firmware runs.
6. **Fail-safe target.** Release to Auto; a fan with no Auto mode goes to its maximum. Implemented in Phase 1.
7. **Build ahead.** Phase 2 builds every actuator kind (duty, levels, firmware curve, boost) and thermal profiles end to
   end on the `sim` backend before any vendor backend uses them.
8. **Issue 003, derived temperatures.** The LHM backend drops "Distance to TjMax" readings. Core Max, Core Average and
   per-core temperatures stay.
