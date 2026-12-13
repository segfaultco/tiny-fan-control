# Framework laptops

Nothing below was seen on a Framework yet: it comes from published sources, and the `framework-ec` backend is tested on
fakes only. It ships `Experimental` on every model until someone runs it on one (see "To verify on a Framework").

Protocol sources, both permissively licensed, so their layouts may be followed closely:

- Chromium EC's `include/ec_commands.h` (BSD-style, "The ChromiumOS Authors"): the memory map and the host commands.
- Framework's `framework-system` (`framework_lib/src/chromium_ec/`, BSD-3-Clause): the Windows driver's interface, the
  only published client of it, and the LPC transports.

## The controller

Every Framework laptop runs a fork of the ChromeOS EC (Chromium EC): a Microchip MEC1521 on the Intel Framework 13, a
Nuvoton NPCX9 on the AMD Framework 13 and the Framework 16. It is not an ACPI EC with fan registers, so
[EC discovery](ec-discovery.md) doesn't apply. It has a memory map to read and host commands to send.

## Reaching it from Windows

**The CrosEC driver** (`\\.\GLOBALROOT\Device\CrosEC`), which `framework_tool` uses. Framework publishes it; whether it
is in the driver bundle of every model, signed for Secure Boot, still has to be checked: early builds needed test
signing. The driver frames the packets and keeps one caller on the bus at a time.

| IOCTL | Code | Buffer, in and out |
|---|---|---|
| Host command | `0x80ECE004`: CTL_CODE(0x80EC, 0x801, buffered, read \| write) | version, command, request size, response size, result: uint32 each; then up to 248 data bytes. 268 bytes in all. |
| Read the memory map | `0x80EC6008`: CTL_CODE(0x80EC, 0x802, buffered, read) | offset, length: uint32 each; then 255 bytes. |

The result is the controller's: 0 is success, anything else a refusal (1 invalid command, 3 invalid parameter, 4 access
denied, 6 invalid version...). The response is what the driver returned less the 20-byte header. The driver refuses
flash writes and PD firmware updates.

**Port I/O**, which `framework_tool` uses on Linux and in UEFI: host command protocol 3 at ports 0x200 (data), 0x204
(command and status, write 0xDA) and 0x800 (packet). The memory map is at 0xE00 on the NPCX models, and through the
MEC's EMI window (address at 0x802, data at 0x804) at offset 0x100 on the MEC. No signed driver here offers those ports:
PawnIO's `LpcACPIEC` module reaches only 0x62/0x66. Not implemented.

## Memory map

One read of 0x24 bytes gives every reading:

| Offset | What |
|---|---|
| 0x00–0x0F | Temperatures 0–15, a byte each: kelvin less 200. 0xFF not present, 0xFE error, 0xFD not powered, 0xFC not calibrated. |
| 0x10–0x17 | Fans 0–3, little-endian uint16 RPM. 0xFFFF not present; 0xFFFE stalled on older controllers. |
| 0x18–0x1F | Temperatures 16–23, only when the thermal version is 2 or more. |
| 0x20–0x21 | "EC": the map is there. |
| 0x23 | Thermal version, of the layout of 0x00–0x1F. |

## Host commands

| Command | Version | Request | Does |
|---|---|---|---|
| `0x0008` get command versions | 0 | command, a byte | a uint32, bit n set when version n is taken |
| `0x0024` set fan duty | 0 | percent, uint32 | every fan, out of thermal control |
| | 1 | percent, uint32; fan, uint32 (the header says a byte; `framework_tool` sends 4) | one fan |
| `0x0052` automatic fan control | 0 | none | every fan, back under thermal control |
| | 1 | fan, a byte | one fan |
| `0x0070` temperature sensor info | 0 | sensor, a byte | name, 32 bytes; type, a byte: 0 CPU, 1 board, 2 case, 3 battery |

Also there, not used: `0x0020`/`0x0021` get and set a fan's target RPM, `0x0050`/`0x0051` the thermal thresholds
(warn, high, halt, fan off, fan max, in kelvin), and Framework's own `0x3E00`–`0x3E2C`, none of them about fans.

## What the backend does

- Probes for SMBIOS manufacturer "Framework", then opens the driver and checks "EC" at 0x20. Writes nothing.
- Lists the fans and temperatures the map has, named by `0x0070`.
- Reads the map once a tick.
- Drives a fan with `0x0024`, hands it back with `0x0052`. Each fan alone when the controller takes version 1 of both;
  with version 0 only, a single fan is driven, and two (the Framework 16) are read only, since v0 drives them together.
- Keeps a driven mark, so that the run after a crash hands every fan back once.

## To verify on a Framework

Elevated, with the CrosEC driver installed, once on an Intel 13, an AMD 13 and a 16:

1. Does the driver ship with Framework's bundle and open with Secure Boot on?
2. The memory map's thermal version, its fans and its sensors; the names `0x0070` gives.
3. The versions of `0x0024` and `0x0052` (a 16 with v0 only would leave its fans read only).
4. A duty is followed (RPM moves within seconds), `0x0052` hands the fan back, and the controller's own control comes
   back by itself after a reboot.
5. Whether the driver answers a process that is not elevated (the service runs as SYSTEM either way).

Then set the tested models in `FrameworkBackend`, as Dell does.
