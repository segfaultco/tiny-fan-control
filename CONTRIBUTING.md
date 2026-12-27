# Contributing

Bug reports, hardware tests and code are all welcome.

## Reporting a problem

Use **Send feedback** in the app, or open an issue, and attach a diagnostics file: **Save diagnostics** in the app, or
`tinyfancontrol diagnostics`. It is a zip of text files without your user and computer names. Look through it first:
issues are public.

A security hole is the exception: report it privately, as [SECURITY.md](SECURITY.md) says.

## Testing on your hardware

This is the most useful help there is. Several laptops and handhelds are supported from published protocols only, and stay
off until someone has tried them on the device; [TODO.md](TODO.md#to-confirm-on-a-device) lists what to check. To turn one
on, save this as `appsettings.json` in `C:\Program Files\TinyFanControl\Service`, with the id from the README's table, and
restart the `TinyFanControl` service:

```json
{ "TinyFanControl": { "Backends": { "framework-ec": { "Experimental": true } } } }
```

Watch the temperatures while you test. Delete the file and restart the service to go back.

## Code

You need Windows, the .NET 11 SDK and, for the MSI, Visual Studio's C++ build tools. The [README](README.md) has the
commands, the layout and the patterns. [AGENTS.md](AGENTS.md) has the rules; they are for people too. In short:

- **Open an issue first** for anything larger than a fix.
- **Never try a change on real fans first.** Use the app's `--demo`, or the service on simulated hardware.
- **Test it.** `dotnet test --solution TinyFanControl.slnx` has to pass, and warnings are errors. A hardware backend is
  tested against a fake of its firmware.
- **New hardware** starts as `Experimental`, with the protocol and its source in `.issue/hw/`.
- **Conventional Commits**, such as `fix(service): …`: the version and the changelog come from them.

## Licence

TinyFanControl is under the [Mozilla Public License 2.0](LICENSE), and so is what you contribute. Only send what you wrote,
or what a compatible licence, such as MIT, lets you pass on: then name its source and its licence in the pull request, and
add it to [THIRD-PARTY-NOTICES.txt](src/TinyFanControl.Installer/THIRD-PARTY-NOTICES.txt).
