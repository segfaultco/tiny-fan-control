# Open issues

Only what is still open lives here. A fixed issue's file is deleted; git history keeps it, and the numbers 001–014 are taken.
Finished plans are deleted the same way: the code and its docs say what was built.

## Open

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
- **Handhelds on a device.** `lenovo-wmi` (Legion Go) and `asus-atk` (ROG Ally) are built from [hw/handhelds.md](hw/handhelds.md)
  and tested on fakes only, so they ship `Experimental`.
- **Legion laptops.** Not started: needs a spike on a device first, written up as `hw/lenovo.md`.
- **Alienware and G series** (`dell-awcc`). Not started: needs a device.
- **ThinkPad EC validation.** `ec` reaches the embedded controller through signed PawnIO modules, LibreHardwareMonitor's or
  the ThinkPad one it embeds, so it needs no new driver or signing. On the X1 Carbon Gen 8 the whole discovery workflow ran with writes
  (2026-12-13): the reads under load found the fan's speed and temperatures, the guarded test drove each level and handed
  the fan back, and the device-private profile it saved drove the fan from curves at once, without a restart
  ([hw/thinkpad.md](hw/thinkpad.md), [hw/ec-discovery.md](hw/ec-discovery.md)). Still open: the built-in `thinkpad`
  profile has no `EcValidation` for this BIOS, so other ThinkPad owners still go through discovery, and the questions
  in [hw/thinkpad.md](hw/thinkpad.md#still-open). The "Find fan controls" setup step is seen only against the demo
  (`--demo-laptop`).
- **Framework laptops on a device.** `framework-ec` drives their ChromeOS EC through Framework's CrosEC driver, from
  published sources ([hw/framework.md](hw/framework.md)), tested on fakes only, so it ships `Experimental`. That file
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

Open-source fan tools (LLT, HandheldCompanion, G-Helper, NBFC) are GPL-family. The project is to be licensed under the
GPL (decided December 2026, licence file not added yet): once it is, their GPL-3-compatible code and data, such as NBFC's
configs, may be used with attribution. Until then, and for the GPL-2.0-only Linux drivers always, they are protocol
documentation only.

## Reference

- [hw/](hw): the fan protocols of [Dell laptops](hw/dell.md), [ThinkPads](hw/thinkpad.md), [Framework laptops](hw/framework.md) and [handhelds](hw/handhelds.md),
  which the backends cite, and how [a fan is found in an unknown EC](hw/ec-discovery.md).
- [measurements/](measurements/README.md): the performance baselines, one per machine.
