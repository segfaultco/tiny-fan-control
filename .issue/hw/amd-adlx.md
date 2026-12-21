# Radeon GPU fans through AMD's ADLX

Seen on one GPU, an RX 9070 XT (display driver 32.0.32029.2010, `amdadlx64.dll` 1.5.0.124, 2026-12-21), driven by
`RadeonFanDriver` in a process of its own, not yet in the service. On by default all the same, as GPU fans through
LibreHardwareMonitor are: the GPU's firmware still protects it. `TinyFanControl:Backends:lhm:Adlx` set to `false` turns
it off.

Protocol source: AMD's ADLX SDK, [GPUOpen-LibrariesAndSDKs/ADLX](https://github.com/GPUOpen-LibrariesAndSDKs/ADLX) (MIT,
"Copyright Advanced Micro Devices, Inc."), headers at version 2.0.0.125: `SDK/Include/ADLX.h`, `ADLXDefines.h`,
`ADLXStructures.h`, `ISystem.h`, `IGPUTuning.h`, `IGPUManualFanTuning.h`, and `SDK/ADLXHelper/Windows/C/ADLXHelper.c` for
how it is loaded. The C halves of the headers (`#else //__cplusplus`) give the function tables.

## Why not LibreHardwareMonitor's control

LibreHardwareMonitor 0.9.6 always offers a fan control for an AMD GPU, and writes it only through Overdrive 5, ignoring
what that returns. Overdrive 5 is for GPUs from before Polaris: an RX 9070 XT's driver reports Overdrive 8 and answers
those calls with `ADL_ERR`. LibreHardwareMonitor still reads the fan's speed and the temperatures.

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
| `IADLXSystem` | 1 `GetGPUs(IADLXGPUList**)`, 8 `GetGPUTuningServices(IADLXGPUTuningServices**)` |
| `IADLXGPU` | 7 `Name(const char**)`, 9 `PNPString(const char**)` |
| `IADLXGPUTuningServices` | 5 `ResetToFactory(gpu)`, 10 `IsSupportedManualFanTuning(gpu, adlx_bool*)`, 16 `GetManualFanTuning(gpu, IADLXInterface**)` |
| `IADLXManualFanTuning` | 3 `GetFanTuningRanges(ADLX_IntRange* speed, ADLX_IntRange* temperature)`, 4 `GetFanTuningStates(list**)`, 5 `GetEmptyFanTuningStates(list**)`, 6 `IsValidFanTuningStates(list*, int* errorIndex)`, 7 `SetFanTuningStates(list*)`, 8 `IsSupportedZeroRPM(adlx_bool*)`, 9 `GetZeroRPMState(adlx_bool*)`, 10 `SetZeroRPMState(adlx_bool)`, then minimum acoustic limit (11–14), minimum fan speed (15–18) and target fan speed (19–22) |
| `IADLXManualFanTuning1` | the same, then 23 `GetDefaultFanTuningStates(list**)`, 27 `GetDefaultZeroRPMState(adlx_bool*)` |
| `IADLXManualFanTuningState` | 3 `GetFanSpeed(int*)`, 4 `SetFanSpeed(int)`, 5 `GetTemperature(int*)`, 6 `SetTemperature(int)` |

`adlx_bool` is a byte. `ADLX_IntRange` is three ints: minimum, maximum, step. Strings ADLX returns are its own, UTF-8.
Results (`ADLX_RESULT`): 0 OK, 3 FAIL, 4 INVALID_ARGS, 5 BAD_VER, 12 NOT_SUPPORTED, 18 RESET_NEEDED, the rest in
`ADLXDefines.h`.

A wrong index doesn't fail cleanly. `IADLXSystem`'s method 7 is `Get3DSettingsServices`: taken for the tuning services, it
wrote pointers over our objects, and the service found no fan tuning or crashed in `amdadlx64.dll`. `RealHardwareTests`
(`TINYFANCONTROL_HARDWARE_TESTS=1`) checks this on a machine with a Radeon.

## Driving the fan

- **A duty is a flat curve.** ADLX takes only a curve of points, five on RDNA 3 and 4, each a temperature in °C and a
  speed in percent. The range is `GetFanTuningRanges`': 30 to 100 % on the RX 9070 XT. The curve is written into the
  list `GetEmptyFanTuningStates` gives, checked with `IsValidFanTuningStates`, then set.
- **Zero RPM** stops the fan below a temperature whatever the curve says, so it is off while the fan is driven.
- **`ADLX_RESET_NEEDED`** is the answer while AMD Software's one-click tuning is on. `ResetToFactory` would clear it,
  but also the user's clocks, voltages and power limit, so it is never called: the user has to reset it.
- **Handing back** writes the curve and zero RPM found when the fan was taken. After a crash those are the crashed run's,
  so the defaults of `IADLXManualFanTuning1` are written instead. A driver without that interface keeps the flat curve.

On the RX 9070 XT the fan ran about 895 RPM at 30 %, 2185 at 60 % and 3375 at 100 %, steady within 3 s, and the read-back
gave the duty each time. Handing back worked, also after the process was killed.

## Still open

On an RX 9070 XT, in the installed service (SYSTEM, session 0):

1. On the tester's driver (`amdadlx64.dll` 32.0.33002.161), where the build with the wrong index lost the GPU's sensors
   and `ADLXInitialize` answered `ADLX_ALREADY_INITIALIZED`: the sensors are back and the answer is `ADLX_OK`. The
   diagnostics zip should list the GPU under "AMD ADLX" with manual fan tuning and "defaults known".
2. Identify, closing the app and stopping the service drive the fan and hand it back.
3. Whether a curve written through ADLX outlives a reboot, or AMD Software puts its own back when it starts.
