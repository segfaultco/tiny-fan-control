# ThinkPad laptops

Everything below was seen on one machine, in December 2026: a **ThinkPad X1 Carbon Gen 8** (machine type 20U9004HIX,
BIOS N2WET52W 1.42, EC firmware 1.05, i7-10510U, Intel graphics only, one fan), unless it says otherwise. The registers come from the firmware's ACPI tables, which Windows gives any process; what
they hold was then read, and the fan driven, from the embedded controller (EC) itself, elevated, on 2026-12-13
("Measured on the device").

Protocol sources: the machine's own DSDT, and the ACPI specification (EC protocol, section 12.3; AML grammar, section 20).
The Linux driver `thinkpad_acpi` and the tools TPFanControl and NBFC describe the same registers; they are GPL: describe and
reimplement, never copy their code or config data.

## What Windows sees

- **No fan interface in WMI.** `root\WMI` has only Lenovo's BIOS-settings classes (`Lenovo_BiosSetting`,
  `Lenovo_SetBiosSetting`, …). No ACPI fan device (`PNP0C0B`, `_FST`, `_FSL`) either, so Windows knows of no fan.
- **The EC** is `ACPI\PNP0C09\0`, with an `ECDT` table; Lenovo's Intelligent Thermal Solution is `ACPI\LEN0100` (service
  `LITSSVC`), its PM driver `IBMPMDRV`.
- **Before the `ec` backend**, Fan Control listed 0 fans and LibreHardwareMonitor's 7 CPU temperatures.

## The EC's registers, as the DSDT declares them

`OperationRegion (ECOR, EmbeddedControl, 0x00, 0x100)`, fields by byte offset. Read with `GetSystemFirmwareTable('ACPI',
'DSDT')`, unelevated, and mapped by `Aml.MapEmbeddedControllerFields`.

| Offset | Field | Bits | Use |
|---|---|---:|---|
| `0x2F` | `HFSP` | 8 | Fan mode: bits 0–2 a level, bit 6 full speed, bit 7 the EC's own regulation |
| `0x35` bit 4 | `FANE` | 1 | Unknown, perhaps whether the fan is enabled |
| `0x78`–`0x7A`, `0x7C`–`0x7E` | `TMP0`–`TMP5` | 8 each | Temperatures, °C; `0x7B` is skipped |
| `0x83` | `HFNI` | 8 | Fan select, on ThinkPads with two fans |
| `0x84` | `HSPD` | 16 | The fan's speed, RPM, little-endian |
| `0xCC`, `0xCD` | `PWMH`, `PWML` | 8 each | Unknown, perhaps the fan's PWM |

## What the firmware's own code writes

The DSDT's code uses `HFSP` six times. Decoded:

- `Store (0x07, HFSP)`: 7 is the top level.
- In a method that logs "…Speed": `If (Arg0 & 0x40000) { Store (1, SCRM); Store (7, HFSP) } Else { Store (0, SCRM);
  Store (0x80, HFSP) }`. 0x80 hands the fan back to the EC.
- `If (HFSP == 0x40) { debug "MAX F…" }`: 0x40 is full speed.

`HSPD` is declared and never used by the firmware's code.

## Reaching the EC

LibreHardwareMonitor 0.9.6 embeds PawnIO's signed `LpcACPIEC` module, which exports `ioctl_pio_read` and `ioctl_pio_write`
on the EC's ports, and makes it public as `LibreHardwareMonitor.PawnIo.LpcAcpiEc` (`ReadPort`, `WritePort`). The installer
already installs PawnIO, and `THIRD-PARTY-NOTICES.txt` already covers the modules built into LibreHardwareMonitor. So no
driver, signing or licence is new.

- **The protocol** is the ACPI specification's: status and command at port 0x66, data at 0x62; read is 0x80 then the
  register, write is 0x81, the register and the value, each byte once the EC has taken the one before (input buffer full,
  bit 1, clear), and a read's answer once the output buffer is full (bit 0).
- **The mutex `Global\Access_EC`** keeps LibreHardwareMonitor and other EC tools apart. Windows' own EC driver doesn't take
  it, so a transaction can meet one of the driver's: transactions are short, tried again, and every write is read back.
- **Without the rights**, `LpcAcpiEc` loads anyway and reads every port as 0. Only a read that completes proves the EC is
  there, so `PawnIoEmbeddedController.TryOpen` reads register 0 first.

## The `ec` backend

The built-in ThinkPad profile matches by firmware, not by model: manufacturer LENOVO, a family starting "ThinkPad", and
`HFSP` at 0x2F and `HSPD` at 0x84 in the DSDT. Levels 0–7 write 0–7, "Full" writes 0x40, release writes 0x80. The
temperatures are the `TMPn` fields that read 1–127 °C when the session opens.

- **A crash** leaves the fan at its level: the EC keeps it until something writes 0x80. The driven mark makes the next run's
  release write it.
- **Level 0 stops the fan.** It is offered (decided 2026-12-12); the CPU still throttles itself when it gets too hot.
- **Unvalidated:** the profile ships with no `EcValidation`, so the service opens the EC only with the device profile
  its user made with discovery ([ec-discovery.md](ec-discovery.md#the-policy)). The `Experimental` option grants
  nothing. A validation for this model and BIOS version, for reads and separately for control, would open it without
  discovery. The built-in level percentages are placeholders; a device profile keeps the speeds its test measured.

## Measured on the device

Elevated, through the discovery workflow (`RealDiscoveryWorkflowTests`, `RealEcReadTests`), 2026-12-13, on AC:

- **At rest** `HFSP` reads 0x80, and `HSPD` 0 while the fan is off. Every write read back as written, and after each test
  and each run `HFSP` read 0x80 again.
- **The temperatures:** `TMP0`, `TMP4` and `TMP5` read the same value and follow the CPU, jumping by up to 16 °C between
  two reads a second apart as work starts; `TMP2` and `TMP3` rise slowly (the case); `TMP1` reads absent (0x80).
- **The fan only turns when the power mode lets the CPU run hot.** In "Best power efficiency" it never turned in 10
  minutes of work; in Balanced or "Best performance" it turned within seconds (0 → 4,100 RPM). Changing the power mode
  didn't write `HFSP`.
- **Levels**, each read once it settled: 0: 2,382 RPM (0 RPM a minute later, once the CPU had cooled), 1: 2,669, 2:
  2,680, 3: 2,742, 4: 2,819, 5: 3,264, 6: 4,680, 7: 4,685, and 0x40: 6,772 RPM. The EC moves the fan in steps it holds
  for seconds, and takes tens of seconds to slow it from full speed.
- **The shared bus:** up to 1 read in 1,500 got a byte meant for Windows' driver, and one 16-bit read gave 65,535; no
  transaction timed out.

## Still open

1. Whether level 0 holds a minimum speed while the CPU is hot, as the 2,382 RPM above suggests.
2. Whether the EC keeps a manual level for minutes, or takes the fan back by itself when it gets hot.
3. `HFSP` after sleep and resume, and after the process is killed with the fan driven.
4. Whether Lenovo's cooling mode (DYTC) writes `HFSP`.
