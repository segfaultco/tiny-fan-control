## Summary

<!-- What changed and why. Link the issue and any `.issue/hw/` protocol note. -->

## Hardware verification level

Check the highest level actually run on this PR:

- [ ] **N/A** — does not touch hardware backends, native interop, or AOT bindings
- [ ] **L0** — unit tests and fakes only (no real hardware)
- [ ] **L1** — header/ABI verified and Native AOT smoke-tested
- [ ] **L2** — real hardware, read-only (`tinyfancontrol diagnostics` output attached)
- [ ] **L3** — real hardware, write + release + crash-recovery verified under Native AOT

## Hardware & blast radius

<!-- Fill in when touching `Hardware.*`, `LhmAotRoots.xml`, `Service`, or `Installer`. Remove if N/A. -->

- **Affected backends / hardware:** <!-- e.g. `lhm` (ADLX / Ryzen SMN / NvApi), `framework-ec`, `lenovo-wmi`, `asus-atk`, `dell-wmi`, `ec` -->
- **Device tested on (if L2/L3):** <!-- model, CPU/GPU, BIOS and driver versions, Windows version, and whether tested as the installed service (SYSTEM, session 0) -->
- **Safety gate / fallback:** <!-- Off by default (`Experimental: true`), behind a config kill switch, or self-verifying with fallback? Note any risk to already-verified hardware. -->
- **Diagnostics / test output:** <!-- Paste or attach redacted `service.txt` or test output. PRs are public. -->

## Checklist

- [ ] `dotnet test --solution TinyFanControl.slnx` passes with zero warnings
- [ ] Native AOT checked if bindings, serialization, or interop changed (CI `Build the MSI` job or local published exe)
- [ ] Untested hardware is marked `Experimental`, with its protocol source cited in `.issue/hw/` (MPL-2.0 clean-room; no GPL code copied)
- [ ] UI changes checked in light and dark mode, with keyboard/screen-reader paths and all `Strings\*\Resources.resw` languages (if applicable)
- [ ] Commits follow Conventional Commits (`fix(scope): …`, `feat(scope): …`)
