# ThinkPad laptops

Everything below was seen on one machine, in December 2026: a **ThinkPad X1 Carbon Gen 8** (machine type 20U9004HIX,
BIOS N2WET52W 1.42, EC firmware 1.05, i7-10510U, one fan), unless it says otherwise. How the `ec` backend may use it is in
[ec-discovery.md](ec-discovery.md#the-policy).

Protocol sources: the machine's own DSDT, and the ACPI specification (EC protocol, section 12.3; AML grammar, section 20).
The Linux driver `thinkpad_acpi` describes the same registers; it is GPL: describe and reimplement, never copy its code.

Windows knows of no fan: `root\WMI` has only Lenovo's BIOS settings, and there is no ACPI fan device.

## The EC's registers, as the DSDT declares them

`OperationRegion (ECOR, EmbeddedControl, 0x00, 0x100)`. Any process can read it with
`GetSystemFirmwareTable('ACPI', 'DSDT')`.

| Offset | Field | Bits | Use |
|---|---|---:|---|
| `0x2F` | `HFSP` | 8 | Fan mode: bits 0–2 a level, bit 6 full speed, bit 7 the EC's own regulation |
| `0x35` bit 4 | `FANE` | 1 | Unknown, perhaps whether the fan is enabled |
| `0x78`–`0x7A`, `0x7C`–`0x7E` | `TMP0`–`TMP5` | 8 each | Temperatures, °C; `0x7B` is skipped |
| `0x83` | `HFNI` | 8 | Fan select, on ThinkPads with two fans |
| `0x84` | `HSPD` | 16 | The fan's speed, RPM, little-endian |
| `0xCC`, `0xCD` | `PWMH`, `PWML` | 8 each | Unknown, perhaps the fan's PWM |

The firmware's own code writes 7 to `HFSP` for the top level and 0x80 to hand the fan back to the EC, and compares it with
0x40, full speed ("MAX F…" in its debug output). It never uses `HSPD`.

Older ThinkPads write 0, 7 and 0x80 to it but never name 0x40: 23 of the 41 ThinkPads in the public ACPI dumps of
[linuxhw/ACPI](https://github.com/linuxhw/ACPI), from the T420 to the T480 and the X1 Carbon 6th. They get the levels 0–7 only.

## Reaching the EC

Through PawnIO's signed modules, embedded unmodified from PawnIO.Modules release 0.2.12 (LGPL): `LpcACPIEC` for the
standard ports, `LpcThinkpadEC` for a ThinkPad's own. Both export `ioctl_pio_read` (a port in, its byte out) and
`ioctl_pio_write` (a port and a byte in). LibreHardwareMonitor's own client isn't used: it answers a failed call with 0.

- **The protocol** is the ACPI specification's: status and command at port 0x66, data at 0x62; read is 0x80 then the
  register, write is 0x81, the register and the value, each byte once the EC has taken the one before (input buffer full,
  bit 1, clear), and a read's answer once the output buffer is full (bit 0).
- **A ThinkPad's own ports** answer the same protocol, with the same registers, at 0x1604 (status and command) and 0x1600
  (data). Windows' driver doesn't use them, so no answer is lost to it: none of 600 readings, against up to 5 % on the
  standard ports, where trying again covers the rest.
- **The mutex `Global\Access_EC`** keeps LibreHardwareMonitor and other EC tools apart. Windows' own driver doesn't take it.
- **The calls are the cost**, not the EC: about 50,000 CPU cycles each, 16 or more for the speed.
- **Reading the EC's memory directly** would take one call. It works on a ThinkPad T14 Gen 2 AMD, whose DSDT puts `ECOR` in
  system memory at 0xFE00DA00 (PawnIO.Modules pull request 162, not merged). This machine's DSDT declares no such window.

## How the fan behaves

- **At rest** `HFSP` reads 0x80, and `HSPD` 0 while the fan is off.
- **A crash leaves the fan at its level:** the EC keeps it until something writes another, or 0x80.
- **Level 0 stops the fan.** It is offered (decided 2026-12-12): the CPU still throttles itself when it gets too hot.
- **The temperatures:** `TMP0`, `TMP4` and `TMP5` read the same value and follow the CPU, jumping by up to 16 °C in a
  second as work starts; `TMP2` and `TMP3` rise slowly (the case); `TMP1` reads absent (0x80).
- **The fan only turns when the power mode lets the CPU run hot.** In "Best power efficiency" it never did in 10 minutes
  of work; in Balanced or "Best performance" it did within seconds.
- **Levels**, once settled: 0: 2,382 RPM (0 a minute later, once the CPU had cooled), 1: 2,669, 2: 2,680, 3: 2,742,
  4: 2,819, 5: 3,264, 6: 4,680, 7: 4,685, and 0x40: 6,772 RPM. The EC takes tens of seconds to slow the fan from full
  speed, in steps it holds for seconds.

## Still open

1. An `EcValidation` for this model and BIOS, for reads and separately for control, so that its owners can skip discovery.
   The built-in profile's level percentages are placeholders until then.
2. Whether level 0 holds a minimum speed while the CPU is hot, as the 2,382 RPM above suggests.
3. Whether the EC keeps a manual level for minutes, or takes the fan back by itself when it gets hot.
4. `HFSP` after sleep and resume, and after the process is killed with the fan driven.
5. Whether Lenovo's cooling mode (DYTC) writes `HFSP`.
