# TinyFanControl

Read @README.md first: the project layout and the patterns the code follows. This file adds what to do and what not to.

## Commands

```powershell
dotnet test --solution TinyFanControl.slnx                                       # builds and tests everything but the MSI
dotnet test --project src/TinyFanControl.App.Tests --filter-class '*SomeTests*'  # one class
dotnet build src/TinyFanControl.WinUI3 -r win-x64                                # the app; needs the -r
dotnet build src/TinyFanControl.Installer                                        # the MSI: slow, publishes with Native AOT
```

- Tests run on Microsoft.Testing.Platform with xunit.v3, so VSTest's `--filter` doesn't work.
- `TinyFanControl.EndToEnd.Tests` installs the MSI in Windows Sandbox. Its tests are explicit and take minutes; run them
  only when asked: `dotnet test --project src/TinyFanControl.EndToEnd.Tests -- --explicit only`.
  `PublishedServiceTests` there needs no sandbox, but the MSI's build and the installed service stopped. CI runs both on
  its own machine, without a sandbox, and a release also `UpdateTests` before anyone gets it.
- `tfcperf verify` takes about 45 minutes and needs an idle machine: see `src/TinyFanControl.Perf/README.md`.

## Don't touch the real fans

The developer's machine may have TinyFanControl installed and running, with real curves.

- Don't stop the installed service, or send it commands that change something, without asking.
- Don't set `CI` or `RUNNER_ENVIRONMENT` to try what CI does. The end-to-end tests would take the machine for one of
  GitHub's: open its fans, uninstall TinyFanControl and delete its curves.
- Run the service on simulated hardware, and only while the installed one is stopped, because both use the same pipe:
  `dotnet run --project src/TinyFanControl.Service -- --TinyFanControl:Backends:sim:Enabled=true`.
- The app has made-up hardware of its own: `--demo`, or `--demo-laptop` for finding fan controls. A copy that is already
  running takes over a new launch, except for a snapshot.
- To see the UI, take a snapshot: a Debug build with `--demo` and `TINYFANCONTROL_SNAPSHOT=<path.png>` renders the window
  to that file and exits. `src/TinyFanControl.WinUI3/Services/DebugSnapshot.cs` lists the variables that pick what it shows.

## Rules

- The app and the CLI never reference `Core`, `App` or `Hardware.*`. The app saves only its own settings, such as where the
  fans are.
- Don't add retries or catch-alls to backends: let the service crash.
- A backend decides which controller drives a fan. Never save pairings.
- Never load backends from a folder: the service runs as SYSTEM.
- Mark untested hardware `Experimental`, and cite the protocol's source in `.issue/hw/`. GPU fans driven through their
  driver (NVIDIA's NvApi, AMD's ADLX) are the exception: the GPU's firmware still protects it.
- The project is MPL-2.0. Don't copy code or data from other fan tools or Linux drivers: most are GPL, so use them as protocol
  documentation only.
- An idle tick costs nothing: no allocations, one wakeup. The tests check the allocations, but only in Release, as in CI:
  `dotnet test --project src/TinyFanControl.App.Tests -c Release`. Information events stay out of the event log.

## Native AOT

What ships is AOT. `tfcperf verify` publishes the service and app that way unless given `--jit`. The harness itself,
the tests and Debug builds run on the JIT, so they don't catch what AOT breaks. Some of it
gives no build warning either. After changing bindings, serialization or interop, run the published exe.

- JSON goes through a source-generated `JsonSerializerContext`.
- Options bound from configuration need `set`: the generated binder silently skips `init`.
- In XAML, use `x:Bind`; `DisplayMemberPath` renders blank.
- `System.Management` throws. Use `WmiConnection` (`Hardware.Lenovo`) or `WmiInterface` (`Hardware.Dell`) as a model.

## Conventions

- Warnings are errors. Fix them rather than suppress them.
- Comments say why, in plain words, and only where the code can't.
- UI work follows `DESIGN.md` and `PRODUCT.md`. Every control needs a keyboard path and a screen reader name, and works in
  light and dark.
- Text the app shows goes in `Strings\<language>\Resources.resw`, in every language there: under an `x:Uid` from XAML,
  through `Models/Strings.cs` from code. `TINYFANCONTROL_LANGUAGE=fr-FR` shows the app in a language; look for cut-off text.
- Conventional Commits, with a scope where one fits: `fix(service): …`. release-please makes the version and the changelog
  from them, so never edit `version.txt` or `.release-please-manifest.json`.
- `TODO.md` holds only open work. When something is done, delete its entry or plan instead of marking it done.
