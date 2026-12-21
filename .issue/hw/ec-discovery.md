# Embedded controller fans: finding a control nobody validated

What the rules in `src/TinyFanControl.Hardware.Ec` rest on, and what they can't do. How each part works is in its doc
comments: `EcPolicy` decides, `EcDiscovery` searches, `EcEvidenceRecorder` and `EcEvidenceAnalysis` read under load,
`GuardedTest` writes, `EcRecovery` hands the fan back after a crash. The whole workflow ran, with writes, on one machine:
the X1 Carbon Gen 8 of [thinkpad.md](thinkpad.md).

## The policy

EC registers aren't standardized: the same 256 bytes hold battery charge limits, keyboard backlight, power-off and BIOS
flags beside the fan, and even reading the wrong one can have side effects. So:

- **No profile, no EC access**: not at startup, not while searching, not for recovery. A profile is a built-in one
  validated for this exact model and BIOS, or the one the user made on this machine (decided 2026-12-13).
- **A user's own profile** needs three things: the firmware's own code points to the control, a test on that machine
  proved it, and the user accepted it. It lapses when the EC layout the DSDT declares changes. A hand-edited file can't
  name a register or value the firmware's code doesn't use.
- **Searching reads the DSDT only.** A test the user started reads the EC first, and writes only once those reads found
  the fan's speed.
- **Writes** go only to the profile's register, with the profile's values, and are read back.
- **After a test that couldn't confirm the hand-back**, nothing drives that fan until the next start hands it back, and
  only through a register and value this firmware's own code uses for that.

## What the reads under load need

- **The fan has to go from off to on during the recording, and the laptop decides whether it does.** Quiet and
  efficiency modes cap the CPU's power instead: with every thread busy for 10 minutes, the X1 Carbon sat at 62–65 °C with
  its fan off. A performance mode may already run it at idle. What worked is a quiet start and Balanced under load:
  found in 77 s.
- **"No speed seen" means unknown**, not "no fan": a register that holds 0 for the whole run looks like an unused one.
- **Single reads lie.** Windows' own EC driver doesn't take the bus mutex, so up to 1 read in 1,500 got its byte.
- **Temperatures follow the load by rank, not in a straight line**, since the firmware may hold the CPU at one level for
  minutes and then let it climb. The fan follows the temperature, not the load.
- **A control can't be proven by reading.** Only the guarded write test does that.

## What the guarded test needs

A fan takes tens of seconds to settle, and the X1 Carbon's EC lowers it in steps it holds for seconds: level 0, which
stops the fan, read 3,663 RPM after a fixed wait, and 1,820 RPM after three reads alike. Hence the long waits in
`DiscoveryTimings`.

## What it can't do

- Validate a machine for others. The user can send their profile (`tinyfancontrol discover --export`); a maintainer turns
  it into a built-in profile's `EcValidation` by hand.
- Find a control the firmware doesn't point to, or a fan whose speed never moves during the reads.
- Drive fans controlled outside the EC's RAM (SMI, WMI, EC commands), ECs with more than 256 registers, or more than one
  fan.
- Reach an EC other than by the ACPI protocol through PawnIO, on the standard ports or a ThinkPad's own.
