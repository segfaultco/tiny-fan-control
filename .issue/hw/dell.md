# Dell laptops

Everything below was seen on one machine, in December 2026: an **XPS 15 9500** (board 05XYW7, SKU 097D, BIOS 1.40.0),
unless it says otherwise. No driver is needed. Every call needs administrator rights.

Protocol sources: the Linux drivers `dell-smm-hwmon`, `dell-wmi-ddv` and `dell-pc`. They are GPL: describe and
reimplement, never copy their code.

## Calling the firmware

Three ACPI-WMI interfaces, called by GUID through `advapi32`: `WmiOpenBlock` with access 0x11, `WmiExecuteMethodW`,
`WmiCloseBlock`. Opening one unelevated fails with error 5; a GUID the machine lacks fails with 4200. Numbers are little-endian.

| | GUID | Instance | Method |
|---|---|---|---|
| Fan commands | `F1DDEE52-063C-4784-A11E-8A06684B9B01` | `ACPI\PNP0C14\WMDG_0` | 1 |
| Device lists | `8A42EA14-4F2A-FD45-6422-0087F7A7E608` | `ACPI\PNP0C14\ADDV_0` | 0x20, 0x22 |
| Thermal modes | `A80593CE-A997-11DA-B012-B622A1EF5492` | `ACPI\PNP0C14\0_0` | 1 |

The fan commands have no usable WMI class, so `System.Management` can't reach them.

## Fan commands

In and out: 32 bytes, four times a uint32 length (4) and a uint32 register, for EAX, EBX, ECX and EDX. EAX takes the command and
returns the result. A result whose low 16 bits are 0xFFFF, or that still is the command, means refused.

| EAX | Does | EBX |
|---|---|---|
| `0x00A3` | reads a fan's level | fan |
| `0x01A3` | sets a fan's level | fan \| level << 8 |
| `0x02A3` | reads a fan's speed, in RPM | fan |
| `0x04A3` | reads the RPM a level is meant to give | fan \| level << 8 |
| `0x10A3` | reads a temperature, in °C | sensor |
| `0x34A3` | takes **all** fans from the BIOS | 0 |
| `0x35A3` | gives **all** fans back to the BIOS | 0 |

Fans and sensors are numbered in the order of the device lists. The type commands `0x03A3` and `0x11A3` are refused.

- **Levels.** 0 is off, 1 is 2800 RPM (3100 measured on the GPU fan), 2 is 4800 (5100). The BIOS also has level 3, 5800 RPM,
  and refuses to set it.
- **Without `0x34A3`,** the BIOS undoes a level within about a second. After it, a level holds (tested for 3½ minutes), each
  fan has its own, and changing the thermal mode doesn't disturb it.
- **After `0x35A3`,** the BIOS runs both fans within a second.
- **A crash** leaves the fans at their level until something sends `0x35A3`.
- **Other Dells** may use `0x30A3`/`0x31A3` instead, or have no such commands.

## Device lists

Input: 4 zero bytes. Output: a uint32 size, the entries, then 0xFF.

- **0x20, fans:** a type (0x00 CPU, 0x02 video), then the speed as a uint16.
  Recorded: `07000000 000000 020000 FF`.
- **0x22, temperatures:** a type (0x00 CPU, 0x11 video, 0x22 memory, 0x44 ambient, 0x52 SODIMM, 0x55 disk, 0x08 unknown),
  then the temperature, minimum and maximum, a signed byte each, and an unknown byte. 11 sensors here.

They give readings too, but the backend takes only the names: the temperatures cost 27 ms of CPU for all 11, against 2 ms for
the one a curve needs.

## Thermal modes

In and out: 44 bytes. A uint16 class 17, a uint16 call 19, four uint32 inputs at byte 4, four uint32 results at byte 20. The first
result is 0 on success.

- **Read:** input 1 is 0. Result 2 has a bit per supported mode, result 3 is the current mode, bits 16–19 of result 4 are the
  acoustic mode.
- **Select:** input 1 is 1, input 2 is the mode, with the acoustic mode << 8.
- **Modes:** 1 Balanced, 2 Cool, 4 Quiet, 8 Performance.

## Cost of a call

| Call | CPU | Longest pause on other threads |
|---|---:|---:|
| Fan command | 2 ms | 0.8 ms |
| Thermal mode | 4 ms | 2.6 ms |
| Fan list | 5 ms | none |
| Temperature list | 27 ms | none |

A tick that only reads a curve's sensor costs the service 3 ms of CPU, and one with the app's window open 47 ms.

## What a thermal mode does to the CPU

The mode limits the CPU's power whoever runs the fans. Measured with all 12 threads busy for 150 s, plugged in; averages of the
last 60 s. "Inside" is the mean of the four ambient sensors, the nearest there is to how warm the case feels. Speed is relative
to the first row. Temperatures carry over from row to row, in this order, so small differences mean nothing.

| Mode | Fans | CPU power | CPU | Inside | Speed | Fan RPM |
|---|---|---:|---:|---:|---:|---:|
| Balanced | BIOS | 32 W | 94 °C | 52 °C | 100 % | 3200, 3500 |
| Quiet | BIOS | 33 W | 89 °C | 51 °C | 102 % | 3700, 4000 |
| Performance | BIOS | 36 W | 97 °C | 53 °C | 106 % | 3500, 3800 |
| Balanced | High | 42 W | 97 °C | 51 °C | 114 % | 4800, 5100 |
| Quiet | High | 35 W | 85 °C | 49 °C | 107 % | 4800, 5100 |
| **Cool** | **High** | **18 W** | **57 °C** | **42 °C** | **68 %** | 4800, 5100 |
| Performance | High | 48 W | 99 °C | 50 °C | 119 % | 4800, 5100 |

- **Cool is the low-power mode.** It dropped the CPU to 10 W within seconds, then let it climb as the case cooled. It was still
  climbing, at 20 W, when its run ended.
- **Quiet isn't.** It only ends the 60 W burst that a load starts with sooner, then holds 35 W.
- **High is faster than the BIOS goes by itself** for a CPU load.
- **Windows' power mode** made no difference (Quiet, High: 35 W in "Best power efficiency" and in "Balanced").
