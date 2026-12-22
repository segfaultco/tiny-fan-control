# TinyFanControl

Fan curves for Windows. A service drives the fans; a tray app and a command line ask it to, over a named pipe.
.NET 11, WinUI 3, Native AOT.

```powershell
dotnet test --solution TinyFanControl.slnx                              # build and test
dotnet run --project src/TinyFanControl.WinUI3 -r win-x64 -- --demo     # the app on made-up hardware; close any running copy first
dotnet build src/TinyFanControl.Installer                               # the MSI; needs Visual Studio's C++ build tools
```

## Layout

```
WinUI3, CLI ──► Ipc ◄── Service ──► App ──► Core ◄── Hardware.*
```

| In `src/`, as `TinyFanControl.*` | Holds |
|---|---|
| `Core` | Curves, sensors, fan controllers, and the backend interfaces. References nothing |
| `App` | The logic the service runs: the tick, control strategies, the hardware runtime. Not the UI |
| `Hardware.*` | One backend per kind of hardware. `Platform` is what they share, `Simulation` a fake machine |
| `Service` | The composition root: the daemon loop, the pipe's server, the update worker |
| `Ipc` | The pipe's messages and client. References nothing |
| `WinUI3`, `CLI` | The two clients |
| `Storage`, `Persistence` | Writing files safely; the service's stores on top of it |
| `Diagnostics`, `Update` | [The zip testers send](src/TinyFanControl.Diagnostics/README.md); the updater |
| `Perf`, `Installer` | [Benchmarks](src/TinyFanControl.Perf/README.md); the WiX MSI |
| `*.Tests` | Next to what they test. `EndToEnd.Tests` drives the installed MSI in Windows Sandbox |

Elsewhere: [TODO.md](TODO.md) is what is open, [.issue/hw](.issue/hw) the fan protocols the backends cite,
[.issue/measurements](.issue/measurements/baselines) the performance baselines, [PRODUCT.md](PRODUCT.md) and
[DESIGN.md](DESIGN.md) what the UI follows, [AGENTS.md](AGENTS.md) the instructions for agents.

## Patterns

- **One owner.** Only the service drives fans and saves curves. Clients know nothing but `IDaemonClient`: the pipe, or the
  demo's made-up hardware.
- **The curves set the tick.** `BackgroundDaemon` sleeps until the next curve is due (each has its own interval, 2 s by
  default and never under 1.5 s), reads the sensors of the curves due, and writes what changed. A curve that a fan's own
  firmware runs is due only every 30 s, to upload it again. While a client watches, it also reads everything every 2 s.
- **Backends.** An `IHardwareBackend` probes the machine, then opens an `IHardwareSession` with its fans and sensors. They
  are compiled in and registered in `HardwareBackends`. One not tested on the device is `Experimental`, off by default.
- **Strategies.** Fans take a duty, fixed levels, a boost or a curve of their own. Each kind has its `FanController` in
  `Core` and its `IFanControlStrategy` in `App`.
- **Crash-only.** Hardware code may throw or hang. The daemon ends the process, Windows starts it again, and the new one
  takes over the fans as it finds them.
- **Fakes at the firmware.** Each vendor backend talks to an interface such as `IDellFirmware`, which its tests replace with
  a fake device.
