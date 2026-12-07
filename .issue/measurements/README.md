# Measurements

- `baseline.json`: what `benchmarks/Verify-Perf.ps1` compares with. Update it with `-UpdateBaseline`.
- `before-after.tsv`: the service before and after the verification loop and the issue 013 fix.
- `knobs.tsv`, `gen0.tsv`: the runtime settings of issue 008.

The `.tsv` files hold one `fcperf` run per line. All of them were taken on 2026-12-07 on one laptop (i7-10750H),
unelevated, on simulated hardware except for the `hw-*` lines, with no build of ours running; other work on the laptop
wasn't ruled out, so only differences between interleaved runs count.
