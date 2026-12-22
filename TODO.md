# To do

Only what is still open. When something is done, delete its entry: git history keeps the rest.

## Release

- **Licence.** The project will be GPL (decided December 2026): add the licence file. From then on, GPL-3-compatible
  code and data from other fan tools, such as NBFC's configs, may be used with attribution. Until then, and always for
  the GPL-2.0-only Linux drivers, they are protocol documentation only.
- **Updates.** The updater is off because no key is trusted, which needs the repository to be public. To go live:
  1. Make two key pairs, one to use and a spare: `openssl ecparam -name prime256v1 -genkey -noout -out release-key.pem`.
     Keep both off GitHub.
  2. Put both public halves in `TrustedKeys` (`UpdateServices.cs`): the base64 that `openssl pkey -in release-key.pem
     -pubout` prints between its first and last line. `AddUpdates_RegistersNothingWithoutATrustedKey` then fails: make
     it assert that the updater is there without any setting.
  3. Create the `release` environment: the maintainer as required reviewer, deployments from `main` only, and the
     secret `RELEASE_SIGNING_KEY` holding the whole `release-key.pem` in use. Nothing checks that installed copies trust
     that key: with the wrong one they refuse the update, until the publish job is re-run with the right one. In
     Settings → Actions → General, allow GitHub Actions to create pull requests, for release-please.
  4. Make the repository public, run `UpdateTests` and `InstalledAppTests` (end-to-end; the release workflow doesn't
     install the MSI), then merge release-please's pull request and approve the publish job. Copies installed before
     that have no updater: they install it by hand once.

## To confirm on a device

- **Desktop board (Super I/O).** A lost write is written again, a fan that keeps losing it shows as degraded, and a
  takeover starts at 100 %.
- **NVIDIA desktop GPU.** The published service reads the fan's speed, drives it and hands it back. Under Native AOT this
  is only checked against native stubs: the test laptop's driver exposes no fan.
- **Ryzen.** The diagnostics say "Read directly from" the CPU, and no warning says its readings differ. Tested on fakes only:
  [cpu-temperatures.md](.issue/hw/cpu-temperatures.md#amd-zen-families-17h-19h-1ah).
- **Radeon.** The installed service on the tester's RX 9070 XT: [amd-adlx.md](.issue/hw/amd-adlx.md#still-open).
- **Legion Go and ROG Ally.** Tested on fakes only: [handhelds.md](.issue/hw/handhelds.md#3-open-questions).
- **Framework.** Tested on fakes only: [framework.md](.issue/hw/framework.md#to-verify-on-a-framework).
- **ThinkPad.** The built-in profile has no `EcValidation`, not even for the X1 Carbon Gen 8 that discovery works on, so
  every owner goes through discovery: [thinkpad.md](.issue/hw/thinkpad.md#still-open). The app's "Find fan controls"
  step has only run against the demo.

## More laptops

None started; each needs a device.

- **Vendor interfaces**, which need no guessing: Legion (`LENOVO_FAN_METHOD` and Gamezone WMI), Alienware and Dell G
  series (AWCC), HP's WMI thermal profiles, ASUS ATK, MSI's EC map. Dell's SMM interface needs a PawnIO spike.
- **NBFC's configs**, once the licence allows: register maps by model, to offer as candidates in the same guarded test.
- **Thermal modes** where the fan itself can't be driven, such as DYTC on ThinkPads.
