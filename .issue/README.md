# Open issues

Only what is still open lives here. A fixed issue's file is deleted; git history keeps it, and the numbers 001–014 are taken.
Finished plans are deleted the same way: the code and its docs say what was built.

## Open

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
