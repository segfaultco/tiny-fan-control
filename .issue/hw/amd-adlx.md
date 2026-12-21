# Radeon GPU fans through AMD's ADLX

No fan has been driven through ADLX on a Radeon GPU yet; starting it has run twice on a tester's GPU, badly both times
(see "Living with LibreHardwareMonitor's ADL"). The rest comes from AMD's published SDK, and `lhm`'s Radeon fan
control is tested on fakes only (see "To verify on a GPU"). It is on anyway, as GPU fans through LibreHardwareMonitor
are: the GPU's firmware still throttles a GPU that gets too hot, and the curve's speed never goes below the GPU's own
minimum. `TinyFanControl:Backends:lhm:Adlx` set to `false` turns it off: ADLX isn't loaded, and LibreHardwareMonitor's
own control, which those GPUs ignore, is offered as before.

## Living with LibreHardwareMonitor's ADL

LibreHardwareMonitor reads the GPU through AMD's ADL (`atiadlxx.dll`, an `ADL2` context of its own); ADLX reaches the
same driver through ADL too, in the same process. On the tester's RX 9070 XT (driver's `amdadlx64.dll` 32.0.33002.161,
2026-12-21), with ADLX started after LibreHardwareMonitor had opened the GPU:

- `ADLXInitialize` answered `ADLX_ALREADY_INITIALIZED` in a process that had never started it. `ADLX_SUCCEEDED`
  counts that answer as success. Taking it for a failure, the service unloaded `amdadlx64.dll` without `ADLXTerminate`.
- From then on every ADL call of LibreHardwareMonitor's answered `ADL_ERR_INVALID_ADL_IDX`, the PMLog included, so the
  GPU had no sensors: no temperature, no fan.
- Stopping the service crashed it in `amdadlx64.dll` (access violation reading 0x8), after LibreHardwareMonitor had
  closed its ADL.

So ADLX is started before LibreHardwareMonitor opens the GPUs, which one of Windows' device lists tells without asking
the GPU, and ended before LibreHardwareMonitor closes them. Its library is never unloaded once ADLX was asked to start.
That did not help. On the same GPU and driver, with ADLX started first:

- `ADLXInitialize` again answered `ADLX_ALREADY_INITIALIZED`, now taken for success.
- ADLX found the RX 9070 XT but answered that it has no manual fan tuning: `IsSupportedManualFanTuning` false.
- LibreHardwareMonitor's ADL still answered `ADL_ERR_INVALID_ADL_IDX` to everything, so the GPU still had no sensors.
- The service crashed eight times in `amdadlx64.dll` (the same place as before) within a second of starting, before
  one start lived.

So ADLX in the same process as LibreHardwareMonitor's ADL is unusable on this driver, and would not drive this fan
anyway. `Adlx` set to `false` brings the temperatures back. What is left to try: `ADLXInitializeWithCallerAdl`, which
AMD made for a process that uses both, with an `ADL2` context of the service's own; or no ADLX at all, writing the fan
through ADL's Overdrive 8 settings.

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
| `IADLXSystem` | 1 `GetGPUs(IADLXGPUList**)`, 7 `GetGPUTuningServices(IADLXGPUTuningServices**)` |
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

On an RX 9070 XT:

1. The diagnostics zip's hardware description lists, under "AMD ADLX", the driver's ADLX version and the GPU with manual
   fan tuning, its speed range, zero RPM and "defaults known". If it says ADLX didn't start, it may refuse a service: it runs
   as SYSTEM, in session 0.
2. The identify button and a fixed duty change the fan's speed, at 30 %, 60 % and 100 %, read in the fan's RPM.
3. Closing the app, or stopping the service, gives back the curve AMD Software showed before, and zero RPM.
4. Killing the service while it drives the fan, then starting it, gives back AMD Software's default curve.
5. Whether a curve written through ADLX outlives a reboot, or AMD Software puts its own back when it starts.
6. A curve at the bottom of the speed range: whether the fan runs or stops.
