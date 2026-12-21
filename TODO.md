# To do

Only what is still open. When something is done, delete its entry: the code says what was built, and git history keeps the rest.
The numbers 001–014 are taken by old issues.

- **Updates.** The updater is off because no key is trusted (`TrustedKeys` in `UpdateServices.cs`), which needs the
  repository to be public. To go live:
  1. Make two key pairs, one to use and a spare: `openssl ecparam -name prime256v1 -genkey -noout -out release-key.pem`.
     Keep both off GitHub.
  2. Put both public halves in `TrustedKeys`: the base64 that `openssl pkey -in release-key.pem -pubout` prints between
     its first and last line. `AddUpdates_RegistersNothingWithoutATrustedKey` then fails: make it assert that the
     updater is there without any setting.
  3. Create the `release` environment: the maintainer as required reviewer, deployments from `main` only, and the
     secret `RELEASE_SIGNING_KEY` holding the whole `release-key.pem` that is in use. Nothing checks that installed
     copies trust that key: with the wrong one they refuse the update, and re-running the publish job with the right
     one fixes it. In Settings → Actions → General, allow GitHub Actions to create pull requests, for release-please.
  4. Make the repository public, run `UpdateTests` and `InstalledAppTests` (end-to-end; the release workflow doesn't
     install the MSI), then merge release-please's pull request and approve the publish job of
     `.github/workflows/release.yml`. Copies installed before that have no updater: they install it by hand once.
- **Duty read-back on a desktop board.** Confirm on a Super I/O chip that a lost write is written again, that a fan that
  keeps losing it shows as degraded, and that a takeover starts at 100 %.
- **Handhelds on a device.** `lenovo-wmi` (Legion Go) and `asus-atk` (ROG Ally) are built from [.issue/hw/handhelds.md](.issue/hw/handhelds.md)
  and tested on fakes only, so they ship `Experimental`.
- **Legion laptops.** Not started: needs a spike on a device first, written up as `.issue/hw/lenovo.md`.
- **Alienware and G series** (`dell-awcc`). Not started: needs a device.
- **ThinkPad EC validation.** `ec` reaches the embedded controller through signed PawnIO modules, LibreHardwareMonitor's or
  the ThinkPad one it embeds, so it needs no new driver or signing. On the X1 Carbon Gen 8 the whole discovery workflow ran with writes
  (2026-12-13): the reads under load found the fan's speed and temperatures, the guarded test drove each level and handed
  the fan back, and the device-private profile it saved drove the fan from curves at once, without a restart
  ([.issue/hw/thinkpad.md](.issue/hw/thinkpad.md), [.issue/hw/ec-discovery.md](.issue/hw/ec-discovery.md)). Still open: the built-in `thinkpad`
  profile has no `EcValidation` for this BIOS, so other ThinkPad owners still go through discovery, and the questions
  in [.issue/hw/thinkpad.md](.issue/hw/thinkpad.md#still-open). The "Find fan controls" setup step is seen only against the demo
  (`--demo-laptop`).
- **Framework laptops on a device.** `framework-ec` drives their ChromeOS EC through Framework's CrosEC driver, from
  published sources ([.issue/hw/framework.md](.issue/hw/framework.md)), tested on fakes only, so it ships `Experimental`. That file
  lists what a Framework has to answer.
- **Other driver-backed backends** (Dell SMM, EC handhelds). SMI access still waits for a PawnIO spike; EC access can
  build on `ec`.
- **NVIDIA GPU (`NvApi`) under Native AOT.** `LibreHardwareMonitor.Interop.NvApi.GetDelegate<T>` calls non-generic
  `Marshal.GetDelegateForFunctionPointer(IntPtr, Type)` (`IL3050`); all 25 `NvAPI_*Delegate` marshalling stubs are
  rooted in `src/TinyFanControl.Hardware.Lhm/LhmAotRoots.xml`. Verified on the Dell XPS 15 9500 (GTX 1650 Ti, driver
  581.95, 2026-12-17): the published Native AOT `TinyFanControl.Service.exe` resolves all 25 delegates (`NvidiaML` too),
  reads GPU temperatures and reports cleanly, keeps the Optimus dGPU asleep in D3 (`dgpu_off`), and marshals both legacy
  (`SetCoolerLevels`) and modern (`ClientFanCoolersGetControl`/`SetControl`) duty-write and hand-back structs cleanly
  against native stubs. Still open: confirm real fan RPM reads, duty writes, and handing control back on a desktop NVIDIA
  GPU whose driver exposes fans (the laptop's EC owns its fans, so cooler/tachometer queries return `NotSupported`).
- **Radeon fans through ADLX on a GPU.** On GPUs whose fan AMD's ADLX tunes, such as the tester's RX 9070 XT, `lhm`
  drives the fan through ADLX's fan curve instead of LibreHardwareMonitor's Overdrive 5 writes, which those drivers
  ignore. Built from AMD's SDK ([.issue/hw/amd-adlx.md](.issue/hw/amd-adlx.md)) and tested on fakes only, yet on by
  default, as NVIDIA's fans through LibreHardwareMonitor are. That file lists what to check on a GPU. **Broken on
  the tester's RX 9070 XT:** with ADLX loaded, LibreHardwareMonitor's ADL loses the GPU (no temperature, no fan),
  the service crashes in `amdadlx64.dll` at start, and ADLX reports no manual fan tuning for the card. Decide whether
  it stays on by default; try `ADLXInitializeWithCallerAdl` or ADL's Overdrive 8 fan settings instead.

Open-source fan tools (LLT, HandheldCompanion, G-Helper, NBFC) are GPL-family. The project is to be licensed under the
GPL (decided December 2026, licence file not added yet): once it is, their GPL-3-compatible code and data, such as NBFC's
configs, may be used with attribution. Until then, and for the GPL-2.0-only Linux drivers always, they are protocol
documentation only.
