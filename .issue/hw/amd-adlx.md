# Radeon GPU fans through AMD's ADLX

One Radeon fan has been driven through ADLX: an RX 9070 XT (display driver 32.0.32029.2010, `amdadlx64.dll`
1.5.0.124, 2026-12-21), by `RadeonFanDriver` in a process of its own as a user, not yet in the service. ADLX starts
with `ADLX_OK` in the same process as LibreHardwareMonitor. It finds the GPU's manual fan tuning: speeds from 30 to
100 % in steps of 1, five points, zero RPM, and the defaults. LibreHardwareMonitor still reads the GPU's temperatures
and fan. What it showed is under "To verify on a GPU". It is on by default, as GPU fans through LibreHardwareMonitor
are: the GPU's firmware still throttles a GPU that gets too hot, and the curve's speed never goes below the GPU's own
minimum. `TinyFanControl:Backends:lhm:Adlx` set to `false` turns it off: ADLX
isn't loaded, and LibreHardwareMonitor's own control, which those GPUs ignore, is offered as before.

## The first runs, and the wrong index

The first builds called `IADLXSystem`'s method 7 for the GPU tuning services. Method 7 is `Get3DSettingsServices`, and
`GetGPUTuningServices` is method 8. So the 3D settings services were asked about the fan. Their method 10, taken for
`IsSupportedManualFanTuning`, is `GetAntiAliasing`: it writes a pointer into the single byte meant for the answer, and
returns an object that is never released. Their method 16, taken for `GetManualFanTuning`, is
`Get3DSettingsChangedHandling`: it writes its pointer over the GPU object.

On a tester's RX 9070 XT (driver's `amdadlx64.dll` 32.0.33002.161), those builds found no manual fan tuning. The
service crashed in `amdadlx64.dll` at start and when it stopped. LibreHardwareMonitor's ADL answered
`ADL_ERR_INVALID_ADL_IDX` to every call, so the GPU had no sensors. `ADLXInitialize` answered
`ADLX_ALREADY_INITIALIZED`, which `ADLX_SUCCEEDED` counts as success.

On the RX 9070 XT above, method 7 either found no manual fan tuning or crashed in the GPU's `Release`, depending on
where the pointer landed. Method 8 does neither. The lost sensors and `ADLX_ALREADY_INITIALIZED` didn't happen there
with either index, so they still have to be checked on the tester's driver, in the service, as SYSTEM.

`RealHardwareTests` (`TINYFANCONTROL_HARDWARE_TESTS=1`) checks this on a machine with a Radeon: ADLX starts, says
whether it tunes each GPU's fan without refusing the question, and the GPU keeps its temperatures. With method 7, the
test process crashes.

ADLX is still started before LibreHardwareMonitor opens the GPUs, which one of Windows' device lists tells without
asking the GPU, and ended before LibreHardwareMonitor closes them. Its library is never unloaded once ADLX was asked
to start, since ADLX may have started threads of its own in it.

Protocol source, permissively licensed, so its layouts may be followed closely:

- AMD's ADLX SDK, [GPUOpen-LibrariesAndSDKs/ADLX](https://github.com/GPUOpen-LibrariesAndSDKs/ADLX) (MIT,
  "Copyright Advanced Micro Devices, Inc."), headers at version 2.0.0.125: `SDK/Include/ADLX.h`, `ADLXDefines.h`,
  `ADLXStructures.h`, `ISystem.h`, `IGPUTuning.h`, `IGPUManualFanTuning.h`, and `SDK/ADLXHelper/Windows/C/ADLXHelper.c`
  for how it is loaded. The C halves of the headers (`#else //__cplusplus`) give the function tables.

## Why LibreHardwareMonitor's control does nothing

LibreHardwareMonitor 0.9.6's `AmdGpu` (`LibreHardwareMonitorLib/Hardware/Gpu/AmdGpu.cs`) always creates a fan control,
and writes it only through `ADL2_Overdrive5_FanSpeed_Set` and `ADL2_Overdrive5_FanSpeedToDefault_Set`, ignoring what
they return. Overdrive 5 is the interface of GPUs from before Polaris. A tester's RX 9070 XT (RDNA 4, 2026-12-21) reports
Overdrive version 8, and its driver answers the Overdrive 5 calls with `ADL_ERR`: the control is offered and never taken.
LibreHardwareMonitor still reads the fan's speed and the temperatures, through the PMLog.

## Reaching it

`amdadlx64.dll`, which AMD's driver installs in System32, loaded from there only, since the service runs as SYSTEM.

1. `ADLXQueryFullVersion(uint64*)` gives the driver's ADLX version: major, minor, release and build, 16 bits each from
   the top.
2. `ADLXInitialize(uint64 version, IADLXSystem**)`, with the older of the driver's version and the headers'. The tables
   only grow, so both know that version's layout.
3. `ADLXTerminate()` at the end, once every object was released; otherwise it answers `ADLX_ORPHAN_OBJECTS`.

All three are cdecl, the methods stdcall: the same on x64.

An object is a struct whose first field points to its table of functions; each takes the object first. Every interface
but `IADLXSystem` starts with `IADLXInterface`: 0 `Acquire`, 1 `Release`, 2 `QueryInterface(const wchar_t* id, void**)`.
An interface's id is its name, such as `L"IADLXManualFanTuning"`. Every list starts with `IADLXList`: 3 `Size`, 4 `Empty`,
5 `Begin`, 6 `End`, 7 `At`, 8 `Clear`, 9 `Remove_Back`, 10 `Add_Back`; then its typed 11 `At_…`, 12 `Add_Back_…`.

| Interface | Index: method |
|---|---|
| `IADLXSystem` | 1 `GetGPUs(IADLXGPUList**)`, 8 `GetGPUTuningServices(IADLXGPUTuningServices**)` (7 is `Get3DSettingsServices`) |
| `IADLXGPU` | 7 `Name(const char**)`, 9 `PNPString(const char**)` |
| `IADLXGPUTuningServices` | 5 `ResetToFactory(gpu)`, 10 `IsSupportedManualFanTuning(gpu, adlx_bool*)`, 16 `GetManualFanTuning(gpu, IADLXInterface**)` |
| `IADLXManualFanTuning` | 3 `GetFanTuningRanges(ADLX_IntRange* speed, ADLX_IntRange* temperature)`, 4 `GetFanTuningStates(list**)`, 5 `GetEmptyFanTuningStates(list**)`, 6 `IsValidFanTuningStates(list*, int* errorIndex)`, 7 `SetFanTuningStates(list*)`, 8 `IsSupportedZeroRPM(adlx_bool*)`, 9 `GetZeroRPMState(adlx_bool*)`, 10 `SetZeroRPMState(adlx_bool)`, then minimum acoustic limit (11–14), minimum fan speed (15–18) and target fan speed (19–22) |
| `IADLXManualFanTuning1` | the same, then 23 `GetDefaultFanTuningStates(list**)`, 27 `GetDefaultZeroRPMState(adlx_bool*)` |
| `IADLXManualFanTuningState` | 3 `GetFanSpeed(int*)`, 4 `SetFanSpeed(int)`, 5 `GetTemperature(int*)`, 6 `SetTemperature(int)` |

`adlx_bool` is a byte. `ADLX_IntRange` is three ints: minimum, maximum, step. Strings ADLX returns are its own, UTF-8.
Results (`ADLX_RESULT`): 0 OK, 3 FAIL, 4 INVALID_ARGS, 5 BAD_VER, 12 NOT_SUPPORTED, 18 RESET_NEEDED, the rest in
`ADLXDefines.h`.

## Driving the fan

ADLX takes no duty: manual fan tuning is a curve of points, five on RDNA 3 and 4, each a temperature in °C and a speed
in percent of the range `GetFanTuningRanges` gives. So a duty is a flat curve: every point at its speed, at the
temperatures the curve had. Zero RPM stops the fan below a temperature whatever the curve says, so it is turned off
while the fan is driven. A curve is written into the empty list `GetEmptyFanTuningStates` gives, checked with
`IsValidFanTuningStates`, then set.

`SetFanTuningStates` and `SetZeroRPMState` answer `ADLX_RESET_NEEDED` while AMD Software's one-click automatic tuning
is on. `ResetToFactory` would clear it, but also the user's clocks, voltages and power limit, so it is never called: the
error asks the user to reset the tuning in AMD Software.

Handing back writes the curve and zero RPM found when the fan was taken. After a crash (the `lhm.driven` mark), the curve
found is the crashed run's flat one, so the defaults of `IADLXManualFanTuning1` are written instead. A driver without
that interface can't give them: the flat curve stays, and the service logs a warning.

The read-back is the curve the driver holds, read while the fan is driven and its read-back is due: its one speed, or of
a curve someone else wrote, the speed furthest from the duty, so the write is made again.

## To verify on a GPU

Shown on the RX 9070 XT above, through `RadeonFanDriver` outside the service:

- A fixed duty sets a flat curve and turns zero RPM off. The fan ran about 895 RPM at 30 %, 2185 RPM at 60 % and
  3375 RPM at 100 %, steady within 3 s, and the read-back gave the duty each time. 30 %, the bottom of the range, runs
  the fan: it does not stop.
- Handing back put back the curve and zero RPM found, and cleared the driven mark. The fan stopped again at 32 °C.
- A process killed while it drove the fan at 60 % left the flat curve and zero RPM off. The next one owed a hand-back,
  wrote the defaults, which here are the curve found, and cleared the mark.

Still to check, on an RX 9070 XT:

1. In the installed service, as SYSTEM in session 0: the diagnostics zip's hardware description lists, under "AMD ADLX",
   the driver's ADLX version and the GPU with manual fan tuning, its speed range, zero RPM and "defaults known". The
   GPU keeps its sensors, and `ADLXInitialize` doesn't answer `ADLX_ALREADY_INITIALIZED`, on the tester's driver too.
2. The identify button, closing the app and stopping the service do through the service what the driver did above.
3. Whether a curve written through ADLX outlives a reboot, or AMD Software puts its own back when it starts.
