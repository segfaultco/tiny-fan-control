# Project Guidelines

## Code Style
- C# projects target `net10.0` with nullable + implicit usings enabled; use file-scoped namespaces.
- Prefer auto-properties for member state; use `init` for configuration-like data and `private set` for runtime-updated values.
- Primary constructors are preferred for simple service/app wiring (`src/FanControl.App/FanControlApp.cs`, `src/FanControl.Core/Services/HardwareProviderFacade.cs`).
- Avoid primary constructors on records when constructor validation is required; keep explicit constructors in validated model records (`FanDevice`, `TemperatureSensor`, `FanController`).
- Preserve model guardrails in `FanCurve`, `FanDevice`, and `TemperatureSensor` (finite/range-safe validation and controllability checks).
- Keep console rendering in CLI commands (`src/FanControl.CLI/Commands/ListCommand.cs`), not in Core/App.

## Architecture
- Layering is strict: CLI -> App -> Core facade -> hardware provider(s).
- DI composition root is `src/FanControl.CLI/Program.cs`.
- Registrations: `IHardwareProvider -> LibreHardwareMonitorProvider`, `IHardwareProviderFacade -> HardwareProviderFacade`, `IFanControlApp -> FanControlApp`.
- `FanControlApp` owns lifecycle/cache behavior (`StartAsync`, `RefreshAsync`, `StopAsync`) over discovered devices/sensors.
- Fan-to-controller association is inferred via identifier transform (`/fan/` -> `/control/`) in `FanControlApp.StartAsync`.

## Build and Test
- Restore: `dotnet restore FanControl.slnx`
- Build: `dotnet build FanControl.slnx -c Debug` (or `-c Release`)
- Test: `dotnet test FanControl.slnx -c Debug`
- Run hardware list command: `dotnet run --project src/FanControl.CLI/FanControl.CLI.csproj -- list`
- Format: `dotnet format FanControl.slnx`
- Format check: `dotnet format FanControl.slnx --verify-no-changes`

## Project Conventions
- CLI intentionally keeps running after invocation via `Task.Delay(Timeout.Infinite)` in `Program.cs`; do not remove unless requested.
- Preserve async flow with cancellation in App APIs (`IFanControlApp`, `FanControlApp`); avoid blocking calls.
- Keep startup/refresh concurrency patterns (`Task.WhenAll`) in `FanControlApp`.
- Keep Core decoupled from CLI concerns and avoid adding CLI references into Core/App.
- `HardwareProviderFacade` currently continues on provider failure; if touching this path, prefer explicit handling over silent broad catches.
- Keep disposal paths intact (`IAsyncDisposable` in app layer, provider `Dispose`).

## Integration Points
- Hardware integration is via `LibreHardwareMonitorLib` in `src/FanControl.Core/Hardware/Providers/LibreHardwareMonitorProvider.cs`.
- CLI stack uses `System.CommandLine` + `Spectre.Console` for command routing and output.
- Provider snapshot discovery/dedup is managed by `UpdateVisitor` keyed by sensor identifier (`TryAdd`).
- Tests use xUnit in `tests/FanControl.Core.Tests` (notably `FanCurveTests`).

## Security
- CLI manifest requests elevated privileges (`src/FanControl.CLI/app.manifest`, `requireAdministrator`).
- Hardware access is opened in provider construction (`Computer.Open()`), so avoid extra probing in constructors.
- Fan write operations must keep controllability and bounds validation safeguards (`FanDevice`).
