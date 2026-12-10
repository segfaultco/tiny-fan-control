# Measurements

`baselines/` holds one baseline per machine, named after its CPU. The verification loop compares with this machine's:
`dotnet run --project src/FanControl.Perf -c Release -- verify`. Write or update it with `--update-baseline`; see
`src/FanControl.Perf/README.md`.
