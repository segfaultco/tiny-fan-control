# modern-fan-control

## FanControl.Service

`FanControl.Service` is a dedicated long-running host for daemon/service scenarios.
It keeps lifecycle orchestration (`InitAsync` -> periodic `RefreshAsync` -> `StopAsync`) outside the CLI command surface.

- Fixed refresh interval: `2000ms`

Use a longer interval to reduce CPU usage and hardware polling pressure.

### Build

```bash
dotnet build
```

### Run service host (console mode)

```bash
dotnet run --project src/FanControl.Service
```
