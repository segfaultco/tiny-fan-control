# AGENTS.md (modern-fan-control)

This repo is a small .NET solution containing:
- `src/FanControl.Core` (library)
- `src/FanControl.App` (application library used by the CLI)
- `src/FanControl.CLI` (console app, assembly name `fancontrol`)

No Cursor/Copilot rules were found inside this repository (only in sibling repos).

## Commands

### Prereqs
- .NET SDK: `dotnet --version` (targets `net10.0`; SDK `10.x` recommended)

### Restore
- `dotnet restore FanControl.slnx`

### Build
- Debug: `dotnet build FanControl.slnx -c Debug`
- Release: `dotnet build FanControl.slnx -c Release`
- Single project: `dotnet build "src/FanControl.CLI/FanControl.CLI.csproj" -c Debug`

### Run
- CLI (lists hardware): `dotnet run --project "src/FanControl.CLI/FanControl.CLI.csproj" -- list`

### Lint / formatting
- Format: `dotnet format FanControl.slnx`
- Verify only: `dotnet format FanControl.slnx --verify-no-changes`

### Tests
No test projects are currently present.

When tests exist:
- All tests: `dotnet test FanControl.slnx -c Debug`
- Single test by fully-qualified name: `dotnet test FanControl.slnx --filter "FullyQualifiedName=Namespace.TypeName.TestName"`
- Single test by substring: `dotnet test FanControl.slnx --filter "FullyQualifiedName~TestName"`
- By trait/category (xUnit/NUnit/MSTest): `dotnet test FanControl.slnx --filter "Category=Unit"`
- Show more output: `dotnet test FanControl.slnx --logger "console;verbosity=detailed"`
- Diagnose hangs/crashes: `dotnet test FanControl.slnx --blame`

## Code style (C#)

### General principles
- Prefer small, composable types with clear responsibilities.
- Keep public APIs in `FanControl.Core` stable and documented via names and types.
- Avoid adding new dependencies unless necessary.

### Namespaces and file layout
- Use file-scoped namespaces when touching files.
- Keep one public type per file (exceptions ok for small `internal` helpers).
- Folder structure mirrors namespaces (already true under `src/`).

### Types and nullability
- Nullable reference types are enabled (`<Nullable>enable</Nullable>`). Do not suppress warnings unless unavoidable.
- Prefer `IReadOnlyCollection<T>` / `IEnumerable<T>` for return types; use `List<T>` only for construction.
- Prefer `required`/constructors for invariants; avoid mutable DTOs unless modeling external data.

### Async/await
- Use `async` all the way; avoid blocking calls (`.Result`, `.Wait()`).
- Return `Task`/`Task<T>`; use `ValueTask` only when performance-sensitive and justified.
- Accept `CancellationToken` for long-running operations or anything that hits hardware/IO.

### Error handling and logging
- Do not swallow exceptions silently.
  - Prefer catching specific exceptions (not `Exception`).
  - If you must continue on provider failure, catch/log and move on.
- Prefer `Microsoft.Extensions.Logging` abstractions in Core services; avoid logging directly from Core with `Console.*`.
- Preserve original exceptions (`throw;`) when rethrowing.

### Dependency injection
- Prefer constructor injection.
- Register interfaces in the CLI composition root (`Program.cs`).
- Core projects should not reference the CLI.

### Imports (`using`)
- Implicit usings are enabled; only add explicit `using` statements when needed.
- Keep explicit `using`s minimal and ordered:
  1) `FanControl.*`
  2) other third-party
  3) `System.*`
- Remove unused usings.

### Formatting
- Use `dotnet format` for automated formatting.
- Indent with 4 spaces.
- Prefer `var` when the RHS makes the type obvious; otherwise use explicit types.

### Naming conventions
- Types/methods/properties: `PascalCase`
- Private fields: `_camelCase`
- Locals/parameters: `camelCase`
- Async methods: suffix `Async`.
- Booleans: `IsX`, `HasX`, `CanX`.

### Collections and LINQ
- Avoid allocating unnecessarily inside hot paths (hardware polling can be frequent).
- Prefer `foreach` over complex LINQ in performance-sensitive code.

### Console/UI output
- Keep raw `Console.WriteLine` usage in the CLI layer.
- Core should return data models; CLI decides how to render.

### Performance / hardware polling
- Avoid extra hardware probes in constructors (hardware access can be slow).
- Prefer caching + refresh methods over repeated enumeration.
- Avoid excessive allocations in polling loops.

## Repo-specific notes / gotchas
- `src/FanControl.CLI/Program.cs` currently waits indefinitely via `Task.Delay(Timeout.Infinite)`; keep this behavior in mind when testing runs.
- `src/FanControl.App` contains the application-layer service (`FanControlApp`) — it is consumed by `FanControl.CLI` via dependency injection and is not a standalone executable.
- `LibreHardwareMonitorProvider` opens hardware access in its constructor; be careful adding additional probes in constructors.

## When changing code
- Run `dotnet build FanControl.slnx`.
- Run `dotnet format FanControl.slnx --verify-no-changes` before PRs.
- If/when tests exist: `dotnet test FanControl.slnx --filter ...` for focused runs.
