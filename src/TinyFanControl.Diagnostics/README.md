# Diagnosing a tester's problem

Ask the tester for a diagnostics file: **Send feedback → Save diagnostics** in the app, or on the command line:

```powershell
tinyfancontrol diagnostics                # a zip on the desktop; works without the service too
tinyfancontrol diagnostics --record 120   # for fans that surge, stick or lag: records for two minutes
tinyfancontrol diagnostics --dumps        # after a crash or a hang
```

| In the zip | Tells |
|---|---|
| `service.txt` | The service's version, memory and configuration; every backend, and every fan controller, also one no fan was paired with; what LibreHardwareMonitor says about the chips, also a Super I/O chip it doesn't know |
| `snapshot.json` | What the app showed: fans, temperatures, curves and their targets, and what finding fan controls is doing (`discovery`) |
| `recording.jsonl` | The same every 2 seconds, with `--record` |
| `events-application.txt` | The service's warnings and errors: curves that failed, fans that don't run their duty, settings that couldn't be saved or restored. The exceptions of crashes. Installs |
| `events-system.txt` | Sleep and wake, and the service's restarts |
| `machine.txt` | Windows, the PawnIO driver, the service's state, other fan programs that run, and which dumps there are |
| `service-data/`, `app-data/` | The saved curves and settings. `ec-profile.json` is the embedded controller profile the user accepted; `ec-device-profile.json` is the fan profile a test made for this machine (its registers, model, firmware version and the evidence); `ec-test.driven` is there when a fan control test was cut short, until the next start hands the fan back |
| `dumps/` | Crash dumps, with `--dumps` |

A file that couldn't be made has the error instead. User and computer names are taken out of everything but the dumps.

## A problem that comes and goes

When the warnings don't tell enough, let the service log everything: when it started, what users changed, sleep and wake,
and when a failed curve or fan worked again. It is off by default, because the event log costs the service half a megabyte.
As an administrator:

```powershell
$service = 'HKLM:\SYSTEM\CurrentControlSet\Services\TinyFanControlService'
Set-ItemProperty $service -Name Environment -Type MultiString -Value 'Logging__EventLog__LogLevel__TinyFanControl=Debug'
Restart-Service TinyFanControlService

Remove-ItemProperty $service -Name Environment   # off again, once the diagnostics file is saved
Restart-Service TinyFanControlService
```

## Not in the zip

- **An install that fails** leaves `%TEMP%\MSI*.LOG`, and an update `update.log` in the service's folder.
- **The app hangs:** Task Manager → Details → `TinyFanControl.WinUI3.exe` → Create memory dump. A service that hangs for a
  minute ends itself, which leaves a dump.

## Reading a dump

In WinDbg, as for any native program: `!analyze -v`, then `~*k`. The symbols are in `TinyFanControl-<version>-x64-symbols.zip`
on the GitHub release (or in `src/TinyFanControl.Installer/obj/payload` for a local build). The MSI doesn't install them.

## What it costs

Nothing until it is used: Windows keeps the events and the dumps. Keep it so: log what goes wrong as
a warning and the rest below that, since the first event the service writes loads all it takes to write one.
