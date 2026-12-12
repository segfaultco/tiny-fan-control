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
  3. Create the `release` environment: the maintainer as required reviewer, deployments from `v*` tags only, and the
     secret `RELEASE_SIGNING_KEY` holding the whole `release-key.pem` that is in use.
  4. Make the repository public, run `UpdateTests` (end-to-end), then push a `vX.Y.Z` tag and approve the publish job
     of `.github/workflows/release.yml`. Copies installed before that have no updater: they install it by hand once.
- **Duty read-back on a desktop board.** Confirm on a Super I/O chip that a lost write is written again, that a fan that
  keeps losing it shows as degraded, and that a takeover starts at 100 %.
- **Handhelds on a device.** `lenovo-wmi` (Legion Go) and `asus-atk` (ROG Ally) are built from [hw/handhelds.md](hw/handhelds.md)
  and tested on fakes only, so they ship `Experimental`.
- **Legion laptops.** Not started: needs a spike on a device first, written up as `hw/lenovo.md`.
- **Alienware and G series** (`dell-awcc`). Not started: needs a device.
- **Driver-backed backends** (Dell SMM, ThinkPad EC, EC handhelds). Wait for a PawnIO spike: EC and SMI access, licence,
  module signing.

Open-source fan tools (LLT, HandheldCompanion, G-Helper, NBFC) are GPL-family: use them as protocol documentation
only, and copy no code or config data.

## Reference

- [hw/](hw): the fan protocols of [Dell laptops](hw/dell.md) and [handhelds](hw/handhelds.md), which the backends cite.
- [measurements/](measurements/README.md): the performance baselines, one per machine.
