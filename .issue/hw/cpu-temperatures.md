# Temperatures read without LibreHardwareMonitor's update

LibreHardwareMonitor can only update a whole chip. On an Intel CPU with 6 cores that moves the thread to every core three
times and sleeps once a core, for clocks, voltages and power that no curve uses. `Hardware.Lhm/Direct` reads only the
registers a curve's sensor needs. LibreHardwareMonitor still finds the hardware, names the sensors, and is what everything
else is read with.

Before a reader is used, and each time the service starts, its readings must be within 10 °C of LibreHardwareMonitor's.
Otherwise the service logs a warning and stays with LibreHardwareMonitor. A direct read that gives nothing falls back to a
whole update in the same tick. `TinyFanControl:Backends:lhm:DirectReads` set to `false` turns all of it off.

**The AMD reader hasn't run on a device yet**, only on fakes. The comparison at start is what keeps a wrong reading from a
curve. To check on a device, elevated: the diagnostics say "Read directly from" the CPU, and the event log has no warning.

The others ran on a Core i7-10750H and a GTX 1650 Ti (Native AOT, elevated, 2026-12-22). Read right before a whole update,
30 times, each core was within 2 °C of it and the GPU within 3 °C. The package, which jumps faster, was within 6 °C and the
hottest core within 18 °C. For each 2 s with one curve and nobody watching:

| The curve follows | Whole update | Direct |
|---|---|---|
| CPU Package | 4.9 Mcycles, 25.5 wakeups | 0.6 Mcycles, 1.2 wakeups |
| Core Max | 4.7 Mcycles, 25.1 wakeups | 1.4 Mcycles, 7.0 wakeups |

## Intel

Both registers hold degrees below TjMax in bits 22:16, and bit 31 says that the reading is valid. TjMax is what
LibreHardwareMonitor read from the CPU (`IA32_TEMPERATURE_TARGET`).

| Register | | Reads |
|---|---|---|
| `0x19C` | `IA32_THERM_STATUS` | on the core it is about: one move of the thread per core |
| `0x1B1` | `IA32_PACKAGE_THERM_STATUS` | on any core |

So a curve on "CPU Package" costs least. "Core Max" and "Core Average" need every core.

## AMD Zen (families 17h, 19h, 1Ah)

The registers are on the system management network (SMN), read from any core through an address and a data port in PCI
configuration space. Other tools use the same ports, so they are shared through the mutex `Global\Access_PCI`.

| Address | Holds |
|---|---|
| `0x59800` | The control temperature: bits 31:21 in eighths of a degree, less 49 °C when bit 19 is set |
| `0x59954` + 4 × CCD | A CCD's temperature: bits 11:0 in eighths of a degree, from -305 °C |
| `0x59B08` + 4 × CCD | The same on models 61h and 44h |

Some early Ryzens report a control temperature above the real one. The offset is taken from the two sensors
LibreHardwareMonitor shows for them.

## NVIDIA

`nvmlDeviceGetTemperature` for "GPU Core", when the machine has one NVIDIA GPU: with several, nothing tells which of them a
sensor is on. The hot spot and the memory's temperature aren't in NVML and still take a whole update. So does a Radeon.
A GPU that is asleep is not asked, as before.

## Sources

- Intel 64 and IA-32 Architectures Software Developer's Manual, volume 3, "Thermal Monitoring", and volume 4 for the
  registers.
- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 0.9.6 (MPL-2.0): `IntelCpu.cs`,
  `Amd17Cpu.cs`. Its embedded, signed PawnIO modules `IntelMSR.bin` and `AMDFamily17.bin` do the reading.
- NVIDIA's NVML API reference.
