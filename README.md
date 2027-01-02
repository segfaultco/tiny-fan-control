<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/icon/TinyFanControl.White.svg">
  <img src="assets/icon/TinyFanControl.Black.svg" width="128" alt="">
</picture>

# TinyFanControl

**Fan curves for Windows.**

[![Latest release](https://img.shields.io/github/v/release/segfaultco/tiny-fan-control?label=release)](https://github.com/segfaultco/tiny-fan-control/releases/latest)
[![CI](https://github.com/segfaultco/tiny-fan-control/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/segfaultco/tiny-fan-control/actions/workflows/ci.yml)
[![Licence: MPL-2.0](https://img.shields.io/badge/licence-MPL--2.0-blue)](LICENSE)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/app-dark.png">
  <img src="assets/screenshots/app-light.png" width="100%" alt="Three views of the app. The curve editor: the CPU's temperature drives three fans, along a curve drawn as a dot matrix with the current reading marked on it. The machine setup: a drawing of a full tower with its fans in place, next to a list that says where each fan sits. The tray flyout: the last 30 seconds of each curve's sensor and fans.">
</picture>

<sub>The app on its demo's made-up hardware.</sub>

</div>

A service drives the fans; a tray app and a command line ask it to, over a named pipe. .NET 11, WinUI 3, Native AOT.

## Install

TinyFanControl needs 64-bit Windows on an Intel or AMD processor. With
[winget](https://learn.microsoft.com/windows/package-manager/winget/):

```powershell
winget install SegfaultCo.TinyFanControl
```

Or with the installer:

1. Download `TinyFanControl-<version>-x64.msi` from the
   [latest release](https://github.com/segfaultco/tiny-fan-control/releases/latest).
2. Run it. It isn't signed with a code-signing certificate, so Windows calls the publisher unknown, and SmartScreen may
   stop it: **More info → Run anyway**. To check the download first, compare `Get-FileHash <the MSI>` with the release's
   `SHA256SUMS`.

Then the app opens and asks where your fans are. Give a fan a curve: the service drives it from then on, also with the app
closed.

Both install the service, the tray app, the `tinyfancontrol` command and, where it is missing, the
[PawnIO](https://pawnio.eu) driver, which reaches the motherboard's fans. Close other fan programs: two can't drive the
same fan. To remove it, use Windows' **Installed apps**. PawnIO has an entry of its own there, and your curves stay in
`C:\Program Files\TinyFanControl\Data`.

| Hardware | Id | State |
|---|---|---|
| Desktop motherboards, GPUs and USB fan controllers, through [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | `lhm` | On |
| Dell laptops | `dell-wmi` | On for the XPS 15 9500, experimental on others |
| ThinkPads and other laptops, through the embedded controller | `ec` | After **Find fan controls** has tested yours; so far tried on one ThinkPad |
| Framework laptops | `framework-ec` | Experimental |
| Legion Go | `lenovo-wmi` | Experimental |
| ROG Ally | `asus-atk` | Experimental |

Experimental means that nobody has confirmed it on the device yet, so it is off:
[CONTRIBUTING.md](CONTRIBUTING.md#testing-on-your-hardware) says how to try it.

## Build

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
| `*.Tests` | Next to what they test. `EndToEnd.Tests` runs the published service, and the installed MSI in Windows Sandbox or on CI's machine |

Elsewhere: [TODO.md](TODO.md) is what is open, [.issue/hw](.issue/hw) the fan protocols the backends cite,
[.issue/measurements](.issue/measurements/baselines) the performance baselines, [PRODUCT.md](PRODUCT.md) and
[DESIGN.md](DESIGN.md) what the UI follows, [AGENTS.md](AGENTS.md) the instructions for agents,
[CONTRIBUTING.md](CONTRIBUTING.md) how to help.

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

## Thanks

To [Fan Control](https://github.com/Rem0o/FanControl.Releases) by Rem0o and
[NoteBook FanControl](https://github.com/hirschmann/nbfc) (NBFC) by Stefan Hirschmann, which inspired this project: the one
for how good fan curves can be on a desktop, the other for bringing fan control to laptops. TinyFanControl is written from
scratch and isn't affiliated with either.

## Licence

[Mozilla Public License 2.0](LICENSE): if you distribute a changed version, you share your changes to these files. What the
installer includes from others is in [THIRD-PARTY-NOTICES.txt](src/TinyFanControl.Installer/THIRD-PARTY-NOTICES.txt).
