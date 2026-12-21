# Embedded controller fans: the policy, and discovery as a last resort

How `EcBackend`, `EcDiscovery` and `EcRecovery` (`src/TinyFanControl.Hardware.Ec`) decide what they may do with a laptop's
embedded controller (EC), and what they can't do. Written in December 2026. The whole workflow ran, with writes, on one
real machine, the ThinkPad X1 Carbon Gen 8 of [thinkpad.md](thinkpad.md). The ThinkPad profile still ships with no
validation: on that laptop, as on every other, the service opens the EC only with the profile its user made there.

EC registers aren't standardized: the same 256 bytes hold battery charge limits, keyboard backlight, power-off and BIOS
flags beside the fan. Reading the wrong one can have side effects too. So the service reaches the EC only through a
profile someone validated on real hardware, or through the one the user made on their own machine: a control the
firmware's own code points to, which a test on that machine proved, with the user's consent (decided 2026-12-13).

## Where the code is

| Folder of `src/TinyFanControl.Hardware.Ec` | What changes there |
|---|---|
| `Transport/` | How bytes reach the EC: the ACPI EC protocol, its ports through PawnIO's signed modules (`PawnIoEcPorts`), the shared bus mutex, tear-safe reads. |
| `Firmware/` | What the ACPI tables declare: the EC's named fields, and the constants the firmware's code uses with them. `EcFirmware` reads the DSDT once for its fields, the controls its code points to, the read plan and the layout fingerprint. |
| `Profiles/` | What the service may do: `EcPolicy`, the built-in profiles and their `EcValidation`s (`ThinkPadProfile`), the allowlisted `EcControlWriter`, the user's saved choice (`EcSelectionStore`) and the device's own profile (`EcDeviceProfile`, `EcDeviceProfileStore`). Another family is one more `IBuiltInProfile`. |
| `Discovery/` | Firmware evidence for an unknown machine (`ControlPatterns`), the reads under load that find its fan (`EcEvidenceRecorder`, `EcEvidenceAnalysis`), and the guarded test of a control. |
| root | `EcBackend` and `EcSession`, which read and drive the fan for the curves, and `EcRecovery`, which hands it back at start after a test was cut short. |

In the app, `TinyFanControlApp.Discovery.cs` holds the workflow both the CLI and the wizard use. `MayDrive` in
`TinyFanControlApp.cs` says who drives the fans.

## The policy

`EcPolicy.Authorize` is the one decision, for startup, a search, a test, accepting a control and recovery alike. It reads
only what Windows already has, the machine's identity and its DSDT (`EcFirmware`), never the EC. In order:

1. A built-in profile may fit the maker and family, and its fields match the firmware's DSDT.
2. One of the profile's `EcValidation`s covers this model and BIOS version exactly.
3. **Reads** are validated: the fan's speed and the temperatures may be monitored. Without that, nothing opens.
4. **Control** is validated separately: its levels, full speed and the hand-back to automatic. Then the control may be
   tested; the fan is driven only after the user accepted it, which saves the opt-in.

The saved choice (`ec-profile.json`) holds only the profile's id and version, the machine and its firmware, and the
opt-in: it names no register, so it can't let the service do more than the profile's validation. A firmware update or a
new profile version asks again. A file from an earlier version, which held a whole discovered profile, is ignored and says
so. The `Experimental` option of the `ec` backend grants nothing.

A built-in profile whose control is validated here always wins. Otherwise the **device profile**
(`ec-device-profile.json`, next to `ec-profile.json`) gives authority to read and drive the fan while it still fits:

- the same maker and family (the product number is kept only for whoever reviews it). A BIOS update keeps it as long
  as the layout holds;
- the same EC layout: `EcFirmware.Layout` is a SHA-256 over the DSDT's EC fields (name, offset, bit, width), sorted, so any
  field that moves, appears or goes away makes the profile stale ("Look for fan controls again");
- its speed and temperature registers are fields the firmware declares, with the right width;
- its control's register and automatic value are a `ControlPatterns` candidate of this firmware, and its values are a
  subset of that candidate's. A hand-edited file that names anything else is refused and left alone.

The device profile was saved only after its test passed and the user accepted it, so it carries the opt-in itself.
Anything short of all this gives no authority, and `open` is never called.

## Discovery

`tinyfancontrol discover` and the wizard's "Find fan controls" step call `EcDiscovery`:

- **On a machine without a validated control** the search reads the DSDT only: the EC's fields
  (`Aml.MapEmbeddedControllerFields`), the constants its code writes and compares (`Aml.FindConstantUses`), and the
  likeliest controls by pattern (`ControlPatterns`: a mode byte, a percentage byte, a PWM byte). It offers up to three
  of them as candidates "Found in the firmware", when the firmware also declares a 16-bit field
  the speed could be in. Searching touches no EC. With none, a note points to Save diagnostics.
- **Testing a control found in the firmware** (`TestFoundAsync`) first reads, then writes:
  1. the firmware-assisted reads below, a few minutes of the CPU working, with no write. If they don't find a fan that
     rises with the heat, it stops there: "Nothing was written", and why;
  2. otherwise the guarded test of the found control, with the speed and temperatures the reads found. Where a built-in
     profile has the same control, its levels are used and the device profile says it confirms that profile.
  3. A passed test proposes an `EcDeviceProfile`: the control, the speed, the temperatures, the machine, the layout,
     the evidence lines and the test's result.
- **Accepting a found control** needs that passed test and an unchanged layout. It saves `ec-device-profile.json` and the
  `ec` backend opens again with it, in the running service: no restart, no other step. Built-in profiles and devices
  made by users go through the same flow.
- **Where only reads are validated**, the fan is already monitored, and the search offers what the firmware points to.
- **Where this device has its own profile**, the search offers it as "Your fan profile", with the evidence it was made
  from. Testing it again measures its levels anew, through the control this firmware's code hands back with; accepting
  saves the profile again with what that test measured, the BIOS version and the date.
- **Where control is validated**, it offers that one control, "Validated for this model". Accepting saves the opt-in.
- **The test** (`GuardedTest`) runs only on request, and the same way for each of them:
  - reads the speed three times, a second apart, and rechecks automatic mode just before the first write;
  - flushes `ec-test.driven` (the register and its automatic value), requests full speed and looks for a rise of at
    least 20 % and 400 RPM within 10 s;
  - when it doesn't, as a laptop still warm from the reads under load runs its fan close to full speed already, writes
    the lowest level, waits for the fan to settle there and requests full speed again: it must then rise as much from
    there. A fan that only winds down as the laptop cools doesn't come back up, so it fails;
  - writes each level and measures it once the fan settled there: it reads every second for at least 20 s, then until
    the last five reads lie within 60 RPM or 4 % of each other and of the five before them, for at most 60 s, and keeps
    their median. A fan takes seconds to slow down or speed up, and the X1 Carbon's controller lowers it in steps it
    holds for seconds, so a fixed wait, or a few reads alike, measured a step on the way (level 0, which stops the fan,
    read 3,663 RPM, and later still 1,820 RPM after three reads alike). Reads above 10,000 RPM (a torn read gave 65,535) don't count;
  - then requests firmware control and reads it back. It stops after 12 minutes, and as soon as the hottest CPU
    temperature reaches 95 °C or can't be read: the curves are paused meanwhile, and the lowest level can stop the fan.
    It checks every second, before the first write too, what the service last refreshed (every 2 s).
  Every level is kept, each at its share of the fastest speed; one that measured no faster than the level below sits
  0.1 % above it, since the percentages must rise. (Keeping only the levels that raised the speed let one level read too
  fast hide the ones above it: the X1 Carbon kept 4 of its 9.) Testing and accepting check the
  policy again first, and accepting needs a passed test; the `ec` backend then opens again with the control.

## Firmware-assisted reads

Evidence for a profile, read live from the EC but only where the firmware's own tables point
(`Discovery/EcReadPlan.cs`, `EcEvidenceRecorder.cs`, `EcEvidenceAnalysis.cs`). Testing a control found in the firmware
runs them first; the opt-in test `RealEcReadTests` runs them alone (`TINYFANCONTROL_EC_READ_TESTS=1`, elevated).

1. **The plan** comes from the DSDT alone. It reads only declared byte and little-endian 16-bit fields, and leaves out:
   - paged windows (bytes declared twice, such as a ThinkPad's battery page at 0xA0, which `HIID` selects);
   - fields wider than 16 bits;
   - bit-flag bytes;
   - fields the firmware's code stores into (`Aml.FindStoreTargets`), except a fan control `ControlPatterns` recognizes.
2. **The recording** starts a pass over the plan every second, however long the one before took, and pauses 5 ms after
   every 8 fields so that the controller keeps time for its own work. With each pass it reads the reference: the hottest
   CPU temperature Windows reads, as the service last refreshed it. It idles at least 10 s, and up to 3 minutes
   while any field still falls (the median of the last 5 passes below that of the 5 before by more than 1 for a byte,
   300 for a word): a laptop still cooling from earlier work, its fan still turning, gives no baseline. Then CPU load
   (`BusyThreadsLoad`) for at least 40 s and at most 3 minutes, ending 15 s after a 16-bit field has read like a turning
   fan for 3 passes in a row, then 15 s cool-down. It never writes (a write throws) and stops at the first field that
   doesn't answer.
3. **The analysis** first takes each reading as the median of itself and its neighbours: Windows' own EC driver doesn't
   take the bus mutex, so now and then a read gets the other reader's byte. A temperature is a byte that rises and falls
   with the reference, or with how a temperature would follow the load (a 20 s first-order lag), whichever it follows
   better, by rank correlation: a firmware that holds the CPU at one level for minutes and then lets it climb doesn't
   follow any one curve. The CPU's own sensor follows the reference, and may jump by up to 30 °C between two passes as
   the work starts; a case sensor lags tens of seconds behind, as the model does. A speed is a word that rises with the
   temperature found that it follows best, not with the load: the firmware runs the fan from a temperature, and the fan
   may turn only minutes into the work. It then checks that the suggested control held its automatic value throughout, and
   proposes a profile. When a word already read a fan's speed while the CPU idled, it says the fan was likely turning
   already and asks for a cool, quiet start; otherwise, when the hottest temperature stops rising without a speed, it
   says the firmware likely limited the CPU's power instead of running the fan.

On ports shared with Windows, the EC protocol checks both buffers and the Windows event flag (`SCI_EVT`) before
each command. If the ports become busy between reads, it releases the bus. A 16-bit field starts over so the two
high bytes and the low byte between them all come from one transaction. A waiting output byte the reader didn't
request is left to its owner for ten times the usual wait.

**On the X1 Carbon Gen 8** (BIOS N2WET52W 1.42, 2026-12-13, on AC), four runs of up to 10 minutes of load, with zero
writes and no failed reads:
- the plan read 25 fields and left out 133;
- `TMP0`, `TMP4` and `TMP5` (0x78, 0x7D, 0x7E) read the same value and followed the CPU (0.83);
- `TMP2` and `TMP3` rose slowly (case temperatures), and `TMP1` reads absent (0x80);
- `HFSP` held 0x80 throughout;
- `HSPD` read 0 throughout: the fan never ran. With all 8 threads busy for 10 minutes, `TMP0` held at 62–65 °C for the
  last 5, and the CPU ran at 86–91 % of its base clock: the firmware limited the CPU's power rather than run the fan.
- Windows was in "Best power efficiency" with Energy saver engaged. Setting "Best performance" for AC took
  (`PowerSetUserConfiguredACPowerMode`), but Energy saver kept the effective mode at efficiency, and with nobody at the
  machine it couldn't be turned off: Settings draws no page while the display sleeps.
- Up to 1 read in 1,500 got a byte that wasn't the register's (0x90, 0x2A), each once, in fields that otherwise hold
  still. One of them read 10752 in a 16-bit field and ended a run's load as a "turning fan"; the 3-pass rule and the
  median now keep such a byte from counting.

Three more runs the same day, with the user at the machine:
- **Efficiency, then Best performance mid-run.** For 384 s the CPU ran at 58–69 % of its base clock and `TMP0` crept from
  45 to 62 °C, the fan off. Energy saver was then turned off and "Best performance" picked (Windows logged the overlay
  change at 08:55:06): within 6 s the CPU ran at 150–200 %, `TMP0` reached 96 °C, and `HSPD` went 0 → 2481 → 4087 RPM
  and held. `HSPD` is the fan's speed. The analysis of the day missed it (`TMP0` followed the load at 0.23 by Pearson,
  the speed at −0.07); by rank, the temperatures follow at 0.80, and the speed follows `TMP0` at 0.92, as the analysis
  now compares them.
- **Best performance from the start, twice.** Both began hot: once just after a build, once with Defender scanning
  (`MsMpEng` over 100 % of a core) after an update. At "idle" `TMP0` read 70–94 °C and `HSPD` already 4,090–4,690 RPM;
  under load `TMP0` held 96–97 °C with the fan at about 4,690 RPM for 10 minutes. With no quiet baseline there is no
  rise to see, so no speed was found; `TMP2` and `TMP3` were (0.87–0.90). The idle phase now waits for the readings to
  stop falling, but a laptop kept warm by background work doesn't get quieter by waiting.
- **Balanced, from a quiet start, with today's recorder and analysis: it works.** 77 s in all. The idle phase waited
  about 20 s while `TMP0` cooled from 51 to 45 °C, fan off. Under load the CPU ran at 141–157 % of its base clock,
  `TMP0` reached 92 °C in 11 s and `HSPD` went 0 → 2497 → 4103 RPM; the load ended 15 s after 3 turning passes, as
  designed. Found: `HSPD` (score 0.95), `TMP0`/`TMP4`/`TMP5` (45–97 °C, 0.95), `TMP3` (0.90), `TMP2` (0.76); `HFSP` held
  0x80. Proposed: speed 84h, control 2Fh (auto 0x80, 9 levels), the same registers and values as the built-in
  `thinkpad` profile, found without it and without a write.

So on this machine the reads identify the fan's speed and the temperatures from evidence, and confirm the control the
firmware's code suggests held its automatic value. They can't prove the control: that is the guarded write test.

### Is it feasible?

Partly. Reading what the firmware declares is safe and cheap, and it finds the temperatures reliably. The fan's speed is
the weak point, and the speed is what makes a profile:

- **The fan has to go from off to on during the recording, and the laptop decides whether it does.** Quiet and efficiency
  modes cap the CPU's power so that the fan stays off; at 65 °C the X1 Carbon simply never needed it. A performance mode
  lets it run, but may already run it at idle, when anything keeps the CPU busy. The contrast that worked on the X1
  Carbon was a quiet start and a performance mode under load. The flow has to ask for a quiet machine and a performance
  mode, check the effective mode (`PowerRegisterForEffectivePowerModeNotifications`), and treat "no speed seen" as
  "unknown", never as "no fan".
- **A register that holds 0 for the whole run is indistinguishable from an unused one.** Only movement is evidence.
- **The bus is shared.** Reads collide with Windows' driver now and then, so every inference has to survive single bad
  bytes, and an inferred write path must be confirmed by reading back over several passes.
- **A control can't be proven by reading.** Even with the speed found, the control is only the firmware's suggestion
  until a guarded write test moves the fan, which is the consent step.

So firmware-assisted reads are worth keeping as one source of evidence, but not as the way most laptops get supported.

### Alternatives to discovery

Ordered by how many machines each could cover per unit of work:

1. **Vendor interfaces** with a documented or well-known protocol, as Dell (WMI), Legion Go and ROG Ally already are:
   DYTC thermal modes on ThinkPads, the `LENOVO_FAN_METHOD` and Gamezone WMI classes on Legions, HP's WMI thermal
   profiles, ASUS ATK on laptops, MSI's EC map (documented by the msi-ec driver), and the ChromeOS EC of Framework
   laptops (`framework-ec`, built).
   No inference: the vendor's firmware defines the fan, and most need no writes to the raw EC.
2. **NBFC's configs**, once the project is GPL: hundreds of community-tested register maps (read and write registers,
   value ranges, the reset-to-auto value) keyed by model. Imported as candidates, matched on the SMBIOS model and checked
   against the DSDT's declared fields (a config whose registers the firmware doesn't declare is suspect). Still unvalidated
   per BIOS, so each one goes through the same consent and guarded test.
3. **Layout fingerprints**: the DSDT's EC field map (names, offsets, widths) hashed, so a profile validated on one model
   applies to siblings that share the firmware layout (ThinkPads share `HFSP`/`HSPD` across many generations).
4. **Thermal-mode control instead of fan control**: where only the firmware's modes can be selected (DYTC, Dell's thermal
   modes, ACPI platform profiles), offer the modes. Less precise, but safe everywhere and often what a user wants.
5. **Firmware-assisted reads**, as above, to confirm 2 and 3 on the user's machine (the temperatures and, in a performance
   mode, the speed) before the guarded test.

## Safety rules

- **No profile, no EC access** without the user asking: not at startup, not while looking, not for recovery. Only a
  test the user started reads an EC no profile covers yet, and writes only after its reads found the fan.
- **Restricted writes.** `EcControlWriter` writes only the profile's register and values, reads each back and retries a
  mismatch once. A monitor-only session has no controller and writes nothing.
- **Recovery.** Once a write was attempted, the test restores firmware control on every exit. An unconfirmed return is
  reported as `HandedBack = false`, even when the user cancels, and its mark stays.
- **While the mark stays**, the EC session refuses to drive the fan (curves and Identify on it fail, other fans keep
  running), searches offer nothing, and tests and accepting are refused, even for a control that passed. Releasing is
  still allowed.
- **At startup** the service hands the fan back before opening any backend. The mark names only a register and its
  automatic value, and is acted on only if this firmware's own code hands the fan back through that register with that
  value, or a control validated for this machine does (`EcPolicy.MayHandBack`). Any other or unreadable mark is never
  acted on and stays for someone to look at.
- **Nothing else may drive the fan during a test**: the app releases every fan first.
- **Curves survive monitor-only.** A fan that is there but can't be controlled keeps its place in its curves, legacy
  per-fan curves included, until it can again. Removing the curve or giving the fan to another curve forgets it.

## In the service and the app

The app runs a search or a test in the background, one at a time, and shows how it goes in the snapshot's `discovery`
(protocol 1: messages 14 start, 15 test, 16 accept, 17 cancel). The protocol stays at 1 until TinyFanControl is released;
from then on every change to it bumps the version. A candidate carries its kind, explanation, evidence, the test's
steps, its caution and what accepting does, so every client shows the same words, and progress says when the test
starts writing. A test first ends an identification and hands every fan back to its firmware; the curves take
them again once it ends. Going to sleep or stopping cancels what runs.

The machine setup gets the "Find fan controls" step when the service reports no fan it can control and can look. It can
be skipped. The confirmation dialog defaults to Cancel and lists the candidate's test steps and caution: for a control found in the
firmware, that the reads come first, that nothing is written unless they find the fan, and what the risk is. While the reads run, the step says the CPU is
working on purpose. `--demo-laptop` shows the validated flow with made-up data.

**Sharing a device profile.** It stays on the machine. Save diagnostics includes it with the rest of the service's data,
and `tinyfancontrol discover --export [--output file]` saves it alone, to send for review. A maintainer turns it into a built-in
profile's `EcValidation` by hand.

**Who may test and accept** (decided 2026-12-12). Any signed-in user can ask the service to test or accept a
validated control. The wizard asks for confirmation. The CLI shows the same steps and caution and asks before testing unless the caller
passes `--yes`; without a terminal to ask in, it writes nothing and says to add `--yes`.

## What it can't do

- **Validate a machine for others.** A device profile serves only the machine it was made on. Validation is added to a
  built-in profile by hand, from a shared device profile or a supervised run on that model and firmware.
- **Find a control the firmware doesn't point to**, or a fan whose speed never moves during the reads (see "Is it
  feasible?").
- **Keep the levels a test measured for a built-in profile.** Accepting a validated control uses the profile's levels,
  whose percentages stay guesses. A device profile keeps what its last test measured.
- **Fans controlled outside the EC's RAM** (SMI, WMI, EC commands), **ECs with more than 256 registers**, and **more than
  one fan**.
- **Other transports**, such as an EC whose memory is mapped: only the ACPI EC's protocol through PawnIO exists, on the
  standard ports or a ThinkPad's own.

The sampling search that watched every register under CPU load and guessed a control from it was removed with this
policy. The reads under load came back only to find the speed and temperatures for a control the firmware points to;
`BusyThreadsLoad` (`TinyFanControl.Hardware.Platform`) makes the load.
