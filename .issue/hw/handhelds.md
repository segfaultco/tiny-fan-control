# Handheld hardware: Legion Go and ROG Ally

> **Research from public sources only. We ran none of it on a device.** Collected December 2026. The sources are
> protocol documentation: several are GPL or non-commercial, so describe and reimplement, never copy their code.

How sure each fact is:

- **[high]** the device's own firmware dump says so, or independent projects agree.
- **[medium]** one project that runs on the device says so, or we inferred it from firmware code.
- **[low]** one user report, an unexplained comment, or sources that disagree.
- **[device]** only a real device can settle it. All of these are collected in [Open questions](#open-questions).

"Firmware" below means the decompiled ACPI tables (DSDT) in hhd-dev/hwinfo. They show exactly what the BIOS does with
a call, up to the point where it writes a register of the embedded controller (EC). What the EC then does is not public.
So a [high] on a byte layout is not a [high] on how the fan behaves.

| | Legion Go (83E1) | Legion Go S (83L3) | ROG Ally / Ally X |
|---|---|---|---|
| Interface | WMI, `root\WMI` | same as Legion Go | `\\.\ATKACPI` driver |
| Driver needed | none known | none known | ASUS System Control Interface |
| Fans | 1 | 1 | 2 (CPU, GPU) |
| Curve | 10 points, fixed 10–100 °C | same layout, units unclear | 8 points, free temperatures |
| Curve read-back | stored values only | has a write side effect | none |
| Read current mode | yes | yes | no |
| Release | select a normal mode again | unproven | write the mode again |
| Suggested first release | Experimental, all controls | reads and profiles only | Experimental, all controls |

---

## 1. Lenovo Legion Go

### 1.1 Which machine

| Model | SMBIOS product | Notes |
|---|---|---|
| Legion Go | 83E1 | vendor `LENOVO`, version `Legion Go 8APU1`, board `LNVNB161216`, BIOS `N3CNxxWW` [high: [dmi][lgo-dmi]] |
| Legion Go S, Z2 Go | 83L3 | BIOS `QCCNxxWW` [high: [dmi][lgos-dmi]] |
| Legion Go S, Z1 Extreme | 83N6, 83Q2, 83Q3 | no public firmware dump found [medium: [HC IDevice][hc-idevice]] |
| Legion Go 2 | 83N0, 83N1 | out of scope, see 1.8 [medium: [HC IDevice][hc-idevice]] |

Match on the product, not on the board name: `LNVNB161216` may not be specific to the handheld [low: our caution].

### 1.2 Interface

ACPI-WMI on device `\_SB.GZFD` (PNP0C14), namespace `root\WMI`. The class definitions (MOF) sit in the firmware, so
Windows' own WMI driver should publish them with no Lenovo driver [medium: [MOF][lgo-mof], [firmware][lgo-39]].
LenovoLegionToolkit asks laptop users to install Lenovo's gaming feature driver, so check on a device [device]
([LLT readme][llt]).

| Class | GUID | Method | Id | Arguments |
|---|---|---|---|---|
| `LENOVO_GAMEZONE_DATA` | 887B54E3-DDDC-4B2C-8B88-68A26A8835D0 | `GetSmartFanMode` | 45 | out uint32 `Data` |
| | | `SetSmartFanMode` | 44 | in uint32 `Data` |
| | | `IsSupportSmartFan` | 43 | out uint32, returns 6 |
| `LENOVO_FAN_METHOD` | 92549549-4BDE-4F06-AC04-CE8BF898DBAA | `Fan_Get_Table` | 5 | in uint8 `FanID`, in uint8 `SensorID`, out uint32 `FanTableSize`, uint32[] `FanTable`, uint32 `SensorTableSize`, uint32[] `SensorTable` |
| | | `Fan_Set_Table` | 6 | in uint8[] `FanTable` (Max 64) |
| `LENOVO_OTHER_METHOD` | DC2A8805-3A8C-41BA-A6F7-092E0089CD3B | `GetFeatureValue` | 17 | in uint32 `IDs`, out uint32 `value` |
| | | `SetFeatureValue` | 18 | in uint32 `IDs`, in uint32 `value` |

[high: [MOF][lgo-mof] for the fan methods, [firmware][lgo-39], [kernel gamezone docs][k-gamezone-doc],
[kernel other docs][k-other-doc]]

- `LENOVO_FAN_METHOD` has **only** those two methods. The laptop ones that LenovoLegionToolkit calls, such as
  `Fan_Set_FullSpeed` and `Fan_GetCurrentFanSpeed`, do not exist here [high: [MOF][lgo-mof] against [LLT][llt-fan]].
- `LENOVO_FAN_TABLE_DATA` exists but looks like a leftover laptop template: two fans, several sensors, speeds in RPM
  up to 5200 in the rows read. Do not use it for limits [medium: [firmware][lgo-39], [MOF][lgo-mof]].
- Event `LENOVO_GAMEZONE_THERMAL_MODE_EVENT`, GUID D320289E-8FEA-41E0-86F9-911D83151B5F, carries the new mode. The
  firmware raises it (notify 0xD9) after a `SetSmartFanMode` call [high: [firmware][lgo-39],
  [kernel gamezone docs][k-gamezone-doc]]. Whether the Legion+Y hotkey raises it too: [device].

**Privileges:** administrator. LenovoLegionToolkit runs elevated for the same classes [medium: [LLT][llt]]. Our
LocalSystem service is enough.

### 1.3 Reads

| What | How | Sure |
|---|---|---|
| Fan RPM | `GetFeatureValue(0x04030001)`; low and high EC bytes. Notes saw about 4022 typical, 7409 at most | high: [firmware][lgo-39], [notes][lgo-notes] |
| Second fan RPM | `0x04030002` always returns 0: there is one fan | high: [firmware][lgo-39] |
| CPU temperature, °C | `GetFeatureValue(0x05040000)` | high that it is an EC temperature byte: [firmware][lgo-39], [notes][lgo-notes] |
| GPU temperature | `0x05050000` always returns 0, so it is absent | high: [firmware][lgo-39] |
| Other EC temperatures | `0x05010000`, `0x05030000`, `0x05080000`, `0x050A0000`, `0x050B0000`; what they measure is unknown. Leave out | low: [firmware][lgo-39] |
| Full speed on? | `GetFeatureValue(0x04020000)`, 1 or 0 | high: [firmware][lgo-39] |
| Current mode | `GetSmartFanMode` | high: [firmware][lgo-39] |

`LENOVO_GAMEZONE_DATA`'s own fan count, fan speed and GPU temperature methods return 0 [high: [firmware][lgo-39]].
Treat a temperature of 0 as missing.

### 1.4 Thermal profiles

| Mode | Value | Default power on AC |
|---|---|---|
| Quiet | 1 | 8 W |
| Balanced | 2 | |
| Performance | 3 | |
| Custom | 0xFF | 30 W (25 W on battery), peaks 32 and 41 W |

[high for the values: [firmware][lgo-39], [kernel gamezone docs][k-gamezone-doc]; medium for the watts:
[notes][lgo-notes], [firmware][lgo-39]]

**Never write 0xE0 (Extreme).** This firmware has a branch for it but it is incomplete (power limits of 0 W) and the
Legion+Y hotkey stops working after it. The Linux driver blocks it by model [high: [kernel gamezone][k-gamezone],
[firmware][lgo-39]]. Write only the four values above.

### 1.5 Firmware curve

Ten points, one fan, one table shared by all modes. Temperatures are **fixed at 10, 20, … 100 °C**: the firmware
ignores the ones you send [high: [firmware][lgo-39]].

**`Fan_Set_Table` buffer**, little-endian. The firmware declares fields up to offset 0x33, so send at least 52 bytes;
we should send 64, zero-padded (the class allows up to 64):

| Offset | Size | Meaning | What the firmware does |
|---|---|---|---|
| 0x00 | u8 | fan id | ignored (HC and LLT write 1, hhd 0) |
| 0x01 | u8 | sensor id | ignored, write 0 |
| 0x02 | u32 | number of speeds | ignored (hhd writes 10, HC 0) |
| 0x06 | 10 × u16 | speeds, 10 °C first | **used**, low byte of each only |
| 0x1A | u8 | padding | ignored |
| 0x1B | u32 | number of temperatures | ignored |
| 0x1F | 10 × u16 | temperatures | ignored |
| 0x33 | u8 | padding | ignored |

[high: [firmware][lgo-39], [hhd][hhd-lenovo], [HC FanTable][hc-fantable]]

**`Fan_Get_Table`** raw result, all u32: the number 10, ten speeds, the number 10, ten temperatures (always
10 … 100). It raises point 10 to point 9 when lower. Pass 0 for both ids [high: [firmware][lgo-39]]. BIOS 26 returns
the speeds in both arrays [high: [firmware 26][lgo-26]].

- **Unit:** percent [high: [hhd][hhd-lenovo], [HC FanTable][hc-fantable], [LegionGoControl][lgc-cal]]. hhd lets users
  enter up to 115, so 100 may not be the fan's real maximum [low: [hhd settings][hhd-lenovo-yml]]. Stay within 0–100.
- **Speed follows the table, down to 20 %.** LegionGoControl measured an 83E1 on BIOS 37, each speed for two minutes
  after five to settle: 20, 40, 60, 80, 100 % gave 1499, 3003, 4520, 6039, 7539 RPM, steady to within 1 %. That was at
  41–56 °C, so it says nothing about load, and the thermal mode is not recorded [medium: [LegionGoControl][lgc-cal]].
- **Lenovo's minimums:** Legion Space never goes below 44, 48, 55, 60, 71, 79, 87, 87, 100, 100 for the ten steps. It
  is also the default Custom curve [medium: [notes][lgo-notes], [hhd][hhd-lenovo], [HC][hc-lgo]]. The firmware does not
  enforce them [high: [firmware][lgo-39]], and hhd lets users turn them off [high: [hhd driver][hhd-lenovo-drv]].
- **Which sensor** the EC follows: unknown [device].

**What makes the table take effect.** Writing it sets an EC flag (`SFNT`) that seems to tell the EC to run the uploaded
table:

| BIOS | Behaviour | Sure |
|---|---|---|
| 26 | no flag in the firmware; the table is probably ignored | medium: [firmware 26][lgo-26] |
| 28 | upload sets the flag, nothing clears it; notes say the 28 beta did not work | medium: [firmware 28][lgo-28], [notes][lgo-notes] |
| 29, 39 | upload sets the flag; selecting **Quiet, Balanced or Performance clears it**; Custom does not | high: [firmware 29][lgo-29], [firmware 39][lgo-39] |

Require **BIOS 29 or later**. LegionGoRemapper accepts 28 [medium: [LGR][lgr]].

- **The flag cannot be read through WMI**, so reading the table back proves what is stored, not that the fan runs it
  [high: [firmware][lgo-39]].
- **The table can be dropped without us.** The same firmware routine runs on the Legion+Y hotkey (Quiet, Balanced,
  Performance, Custom, Quiet …) and on EC query `_Q3C`, which re-applies the current mode [high:
  [firmware][lgo-39]]. The notes say `_Q3C` comes "periodically"; plugging in the charger is another guess [device].
  If it does fire on its own, a table uploaded in Quiet, Balanced or Performance is lost **with no mode change** to
  see.
- **Does it need Custom mode? Sources disagree.** The kernel docs and LegionGoRemapper say yes, and LegionGoRemapper
  switches to Custom and waits 0.3 s first ([kernel gamezone docs][k-gamezone-doc], [LGR code][lgr-space]). hhd and
  HandheldCompanion upload in any mode, and the firmware has no such check ([hhd driver][hhd-lenovo-drv],
  [HC][hc-lgo], [firmware][lgo-39]). [device]

### 1.6 Full speed, release, persistence

- **Full speed:** `SetFeatureValue(0x04020000, 1)`, and 0 to end it [high: [firmware][lgo-39]; HC uses it:
  [HC][hc-lgo]].
- **Never write feature 0x04030001** (target RPM). The firmware computes the high byte wrongly, the notes say it does
  not work, and the Linux docs warn that a low value stops the fan [high: [firmware][lgo-39], [notes][lgo-notes],
  [kernel other docs][k-other-doc]].
- **Release:** select a mode that clears the flag. hhd goes to Performance and back to the user's mode
  [medium: [hhd driver][hhd-lenovo-drv]]. In Quiet, Balanced or Performance, writing that same mode again is enough
  by the firmware; from Custom it must go through one of the three [medium: [firmware][lgo-39]].
  HandheldCompanion instead writes the default table and leaves it on ([HC][hc-lgo]).
- **A release can fail silently.** The mode routine waits at most 300 ms for a firmware lock and then does nothing,
  while the stored mode value has already changed. Nothing we can read shows it [medium: [firmware][lgo-39]].
- **Reboot and sleep:** not documented. hhd and HC apply the curve again at start [medium: [hhd driver][hhd-lenovo-drv],
  [HC][hc-lgo]]. [device]
- **After a crash** the table keeps running until a mode change [medium: [firmware][lgo-39]].

### 1.7 Vendor software and risks

- **Legion Space** writes the same table and modes. HandheldCompanion checks every 4 seconds for processes
  `LegionGoQuickSettings`, `LegionSpace`, `LSDaemon` and service `DAService`, and only warns [high:
  [HC watcher][hc-ls-watcher]]. Its wiki says stopping `DAService` is not enough: disable it and reboot [medium:
  [HC wiki][hc-wiki]].
- **A bad curve overheats the machine.** LegionGoRemapper warns of thermal shutdown, and the HC wiki traces shutdowns
  under load to bad fan curves [medium: [LGR][lgr], [HC wiki][hc-wiki]]. One user on BIOS 29–35 had the fan stuck low
  until the custom curve was turned off, with no cause found [low: [forum][ub-3265]].
- No report of a bricked device was found. Values never to write: mode 0xE0, feature 0x04030001, and a table with 0 %
  at the hot end.

### 1.8 Legion Go S and Legion Go 2

**Legion Go S (83L3)** has the same classes, method ids, feature ids and buffer layout, but the EC side differs
[high unless marked: [firmware 16][lgos-16], [firmware 17][lgos-17]]:

- **`Fan_Get_Table` can write.** If the last point in the EC is 0, it fills in 1, 2, 3, 4, 5, 6, 7, 7, 7, 7. Never
  call it in a probe or before the fan is acquired.
- Those placeholders look like **levels, not percent**. hhd writes the same percent table as on the Legion Go
  [low; [hhd][hhd-lenovo]]. If levels are right, a percent table is out of range. [device]
- **Turning full speed off turns the custom table on**, uploaded or not (flag `CMFT`). With an empty or placeholder
  table that may run the fan far too slowly. Never write `0x04020000 = 0` as a precaution.
- Nothing in the firmware clears that flag on a mode change, so **release is unproven**; only hhd's mode bounce
  suggests that the EC does it [low: [hhd driver][hhd-lenovo-drv]]. [device]
- The hotkey's Custom mode also turns the custom table on.
- `GetCPUTemp` (gamezone) returns 0; use feature 0x05040000. The mode event arrives as notify 0xE7.

Ship it with **readings and thermal profiles only**. Leave Custom out of its profiles until a device is tested. The
Z1 Extreme models (83N6, 83Q2, 83Q3) have no public dump: assume the same, at lower confidence.

**Legion Go 2 (83N0, 83N1):** leave out. Users report that its firmware ignores the WMI curve while full speed works;
HandheldCompanion drives its EC directly, which needs a kernel driver [medium: [forum][ub-11666],
[LeGo2 tool][lego2], [HC Go 2][hc-lgo2]].

---

## 2. ASUS ROG Ally and Ally X

### 2.1 Which machine

| Model | Board or product contains | Evidence |
|---|---|---|
| ROG Ally | RC71L | firmware dump |
| ROG Ally X | RC72L (sold as RC72LA) | firmware dump |
| Xbox Ally X | RC73XA | [firmware dump][xallyx]; same ids, small differences |
| Xbox Ally | RC73YA | no dump found |

[high for RC71L and RC72L: [kernel][k-asus]; medium for the Xbox models: [HC IDevice][hc-idevice]]. Everything below
is for Ally and Ally X. Treat the Xbox models as Unsupported at first.

### 2.2 Interface

Open `\\.\ATKACPI` for read and write, sharing both, existing only. It comes from the **ASUS System Control
Interface** driver; G-Helper lists it as required [high: [G-Helper][gh-acpi], [requirements][gh-req]]. No handle means
no driver: report Unsupported.

- IOCTL **0x0022240C** (buffered) [high: [G-Helper][gh-acpi], [HC][hc-asus]]. It ends up in ACPI method
  `\_SB.ATKD.WMNB` [medium: [Ally firmware][ally], [kernel][k-asus]].
- **Privileges:** a standard user is enough; G-Helper's manifest asks for no elevation [high:
  [manifest][gh-manifest]]. Our service is fine.
- The WMI class `AsusAtkWmi_WMNB` reaches the same method but passes a single u32 value, so it cannot send a curve
  [medium].

Input buffer, little-endian:

| Offset | Size | Meaning |
|---|---|---|
| 0 | u32 | method: `DSTS` 0x53545344 reads, `DEVS` 0x53564544 writes |
| 4 | u32 | length of the arguments that follow |
| 8 | u32 | device id |
| 12 | | payload: a u32 value (arguments 8 bytes long), or a 16-byte curve (20 bytes long) |

[high: [G-Helper][gh-acpi], [HC][hc-asus], [Ally firmware][ally]]

The output buffer is 16 bytes in G-Helper. A scalar `DSTS` gives a u32; subtract 0x10000, and a negative result means
the id is not supported. `DEVS` gives 1 when accepted [high: [G-Helper][gh-acpi]]. **For a curve, 1 only means that
the EC took the command, not that it will follow the curve** [medium: [Ally firmware][ally]].

### 2.3 Reads

| What | `DSTS` id | Decoding | Sure |
|---|---|---|---|
| CPU fan | 0x00110013 | low 16 bits × 100 = RPM; a raw value above 120 is invalid (a busy EC gives 655) | high: [Ally firmware][ally], [G-Helper][gh-hw] |
| GPU fan | 0x00110014 | same | high: same |
| CPU temperature | 0x00120094 | °C; **0 means no reading** | high: [Ally firmware][ally], [G-Helper][gh-acpi] |
| "GPU" temperature | 0x00120097 | °C, EC sensor `ETS0`; 0 means no reading. Not proven to be the GPU | medium: same |

- RPM comes in steps of 100.
- There is **no middle fan**. HandheldCompanion writes one anyway; nothing happens [high: [Ally firmware][ally],
  [HC][hc-asus]].
- **The current mode cannot be read.** `DSTS` on 0x00120075 returns a constant (0x00010003 on Ally and Ally X)
  [high: [Ally firmware][ally], [Ally X firmware][allyx]].

### 2.4 Thermal profiles

`DEVS` 0x00120075 with:

| Value | ASUS name | Other tools' name |
|---|---|---|
| 0 | Performance | balanced |
| 1 | Turbo | turbo, overboost |
| 2 | Silent | silent |

[high: [Ally firmware][ally], [kernel][k-asus], [G-Helper][gh-acpi], [HC][hc-asus]]

**Never write 3, 4 or anything else.** The Ally firmware has no branch for them and goes on with an unset value after
it has already reset the fans. G-Helper's "manual" 4 is for other models [high: [Ally firmware][ally],
[Ally X firmware][allyx]].

### 2.5 Firmware curve

`DEVS` 0x00110024 for the CPU fan, 0x00110025 for the GPU fan. The payload is 16 bytes: **eight temperatures (u8, °C),
then eight speeds (u8, percent)** [high: [Ally firmware][ally], [kernel][k-asus], [G-Helper][gh-acpi], [HC][hc-asus]].

- Temperatures are free, but both rows must never fall [high: [kernel][k-asus]]. hhd uses 30, 40, … 100 °C on the
  Ally [high: [hhd ASUS][hhd-asus]]; G-Helper keeps point *i* (from 0) between 30 + 10*i* and 40 + 10*i* [high:
  [G-Helper fans][gh-fans]].
- **100 % or 99 %?** HandheldCompanion caps at 99, noting that some older BIOSes misbehave at 100. G-Helper and hhd
  allow 100 [low; [HC][hc-asus]]. [device]
- **Never send an all-zero curve.** G-Helper refuses to [high: [G-Helper][gh-acpi]].
- **No read-back.** `DSTS` on the curve ids returns the **factory** curve for a mode, never the uploaded one. Its
  mode argument is also numbered differently: 0 balanced, 1 silent, 2 turbo [high: [Ally firmware][ally]].
- **Per-point minimums** come from `DSTS` 0x00110026 (CPU) and 0x00110027 (GPU), 8 bytes of percent. G-Helper draws
  them at 30 + 10*i* °C [medium: [G-Helper fans][gh-fans], [Ally firmware][ally]].
- The factory curve per hhd: 40, 45, 55, 63, 68, 74, 74, 74 °C at 10, 20, 66, 86, 132, 188, 188, 188 **of 255**
  [low: [hhd ASUS][hhd-asus]].
- **The curve is advice.** The G-Helper author, on his own Ally, found that the firmware keeps the fans off until
  about 55–60 °C and overrides what an app sets [medium: [discussion][gh-2272], [FAQ][gh-faq]].
- Each fan has its own curve, but hhd and HandheldCompanion send the same one to both [high: [hhd ASUS][hhd-asus],
  [HC][hc-ally]].

Leave these alone: 0x00110022 and 0x00110023 (fan range, G-Helper's fallback for other models) and all power-limit ids
[our recommendation].

### 2.6 Full speed, release, persistence

- **Release: write the mode.** Any write to 0x00120075, even the same mode, makes the firmware first reset both fans'
  curves (EC commands 0x23 and 0x2A, meaning inferred). Linux does the same and says that it is the only way back to
  default on such machines [high: [kernel][k-asus], [hhd ASUS][hhd-asus]; medium for the two EC commands:
  [Ally firmware][ally]].
- So **choosing a profile always drops the curves**. Send the mode first, wait 100 ms as G-Helper does, then the
  curves [high: [G-Helper mode][gh-mode]].
- **Full speed:** `DEVS` 0x00110013 = 1, then 0. The firmware sets an EC bit, which cannot be read; the kernel uses it
  on some machines, G-Helper and HandheldCompanion do not use it on the Ally [medium: [Ally firmware][ally],
  [kernel][k-asus]]. Leave it out. [device]
- **Reboot:** resets to default [medium: [FAQ][gh-faq]; one Ally user agrees: [report][ally-user]]. G-Helper applies
  everything again at start, on resume and on a charger change [high: [G-Helper mode][gh-mode]].
- **After a crash** the curve keeps running until a mode write or reboot [medium: [Ally firmware][ally]].

### 2.7 Vendor software and risks

- **Armoury Crate SE** sets modes and curves too, and a mode write from it drops ours. HandheldCompanion watches the
  services `ArmouryCrateSEService`, `AsusAppService` and `ArmouryCrateControlInterface`, and only warns [high:
  [HC watcher][hc-ally-watcher]]. G-Helper on an Ally stops `ArmouryCrateSEService`, `ArmouryCrateService` and
  `LightingService`, and can disable the other ASUS services [high: [G-Helper services][gh-svc]].
- A running G-Helper or HandheldCompanion is the same kind of conflict [our recommendation].
- On 28 ASUS laptops, power-limit writes need an active custom curve. The Ally is not on that list [medium:
  [lkml][lkml]].
- No report of a bricked Ally was found. Values never to write: mode 3 or above, all-zero curves.

---

## 3. Implications for our backend contract

Neither device has a duty or level register we should use, so **`DutyController` and `LevelController` are not used**.

| Our type | `lenovo-wmi`: Legion Go | `asus-atk`: Ally, Ally X |
|---|---|---|
| `FanDevice` | 1 | 2 |
| `TemperatureSensor` | CPU | CPU |
| `FirmwareCurveController` | one; `FirmwareCurveShape([10, 20, … 100])` | two; `FirmwareCurveShape([30, 40, … 100])` |
| `FirmwareCurveShape.SensorId` | `null` (unknown) | `null` (unknown) |
| `AcquireHandler` | none; do not switch to Custom | none |
| `UploadHandler` | `Fan_Set_Table`, 64 bytes | `DEVS` curve, 16-byte payload |
| `ReadBackHandler` | `Fan_Get_Table`; proves storage only | `null` |
| `ReleaseHandler` | select the current mode again; from Custom, go through Performance and back | write the mode again; affects both fans |
| `BoostController` | not used; a fan has one controller and the curve is worth more | not used |
| `ThermalProfileControl` | Quiet, Balanced, Performance, Custom; `RefreshHandler` reads it | Silent, Performance, Turbo; `RefreshHandler` is `null` |
| Probe | product 83E1 (the curve needs BIOS 29 or later), and the WMI classes exist | RC71L or RC72L, and `\\.\ATKACPI` opens |

Legion Go S: fan, temperature and profiles without Custom; no controller. Probe must never call `Fan_Get_Table`.

### How the contract covers it

1. **Firmware drops a curve silently:** on a profile change, a hotkey, the charger or the vendor's app.
   `FirmwareCurveStrategy` uploads the table again every 30 s, so no backend has to notice.
2. **A profile write is the only release, and every fan is released at every start.** `DrivenMark`, a file that exists
   while a table may be running, remembers it across a crash. Without the mark nothing is written. With it, the Legion
   Go selects the mode it reads; the Ally selects the one last chosen in the app, or Performance.
3. **Ally release is for both fans at once.** The other fan gets its curve back with the next 30 s upload.
4. **Minimums differ per step:** `FirmwareCurveShape.MinPercents`. Both devices have our own. The Legion Go's are 20 up
   to 50 °C, then 30, 45, 60, 80, 100: Legion Space's are louder than any quiet curve below 90 °C. The Ally's are
   0, 0, 0, 0, 20, 40, 60, 80, not the ones its firmware reports in 0x00110026 and 0x00110027.
5. **Acquiring a Legion Go doesn't switch to Custom,** which would raise the power limit (from 8 W in Quiet to 30 W).
   The evidence that a table needs it is split.
6. **Not covered: vendor software.** `ProbeResult` has no Conflict, so the user has to close it.

### Open questions

Only a device can answer these. They are the test list for the first person who has one.

| Device | Question | Why it matters |
|---|---|---|
| Legion Go | Does a curve at our minimums keep it cool under load? | point 4 |
| Legion Go | Does the table run outside Custom mode? | decides point 5 |
| Legion Go | When does `_Q3C` fire, and does the hotkey raise the mode event? | how often to upload again |
| Legion Go | Does the table survive sleep, hibernation, reboot? | startup release |
| Legion Go | Are the WMI classes there on a clean Windows without Lenovo drivers? | probe |
| Legion Go | Is 100 the fan's maximum? Does the EC step or interpolate? Which sensor? | curve accuracy |
| Legion Go S | Percent or levels? Does a mode change end the custom table? | whether to offer a curve at all |
| Ally | Does the firmware honour the curve below 55–60 °C? Does it enforce 0x00110026/27? | what the UI may promise |
| Ally | Is 100 % safe, or cap at 99? | `maxPercent` |
| Ally | Does a mode write really reset both curves? Is 100 ms enough? | release safety |
| Ally | What does 0x00120097 measure? Which sensor drives the GPU fan? | sensor names |
| Ally | Does the curve survive sleep? Does the full-speed bit work? | resume, boost |
| Both | With the vendor app stopped, does anything else write the fans? | conflict list |

### How sure overall

| Device | Interface and bytes | Control really works | Release |
|---|---|---|---|
| Legion Go | high | medium | medium |
| Legion Go S | medium | low | low |
| ROG Ally, Ally X | high | medium | high |

---

## 4. Sources

Links are pinned to the commit we read where the host allows it. Kernel sources were read at commit 3056a4a2.

| Project | Licence | Used for |
|---|---|---|
| [hhd-dev/hwinfo][hwinfo] | none stated | firmware dumps; our main evidence |
| [seerge/g-helper][gh] | GPL-3.0 | ASUS protocol on Windows |
| [Valkirie/HandheldCompanion][hc] (HC) | CC BY-NC-SA 4.0 | both devices on Windows |
| [hhd-dev/hhd][hhd] | LGPL-2.1 | both devices on Linux |
| [aarron-lee/LegionGoRemapper][lgr] (LGR) | BSD-3-Clause | Legion Go on Linux |
| [terrornoize/LegionGoControl][lgc] | none stated | Legion Go on Windows; fan speeds measured on a device |
| [LenovoLegionToolkit][llt] (LLT) | GPL-3.0, archived | Lenovo laptops; shows what differs |
| [corando98/LLG_Dev_scripts][llg] | unclear | same notes as hwinfo's readme |
| Linux kernel | GPL-2.0-or-later | ASUS and Lenovo drivers and docs |
| [Rodpad/LeGo2-Fan-Control][lego2] | GPL-3.0 | Legion Go 2 |

[hwinfo]: https://github.com/hhd-dev/hwinfo/tree/d9508123
[lgo-notes]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/legion_go/readme.md
[lgo-dmi]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/legion_go/acpi-N3CN39WW/dmi.txt
[lgo-mof]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/legion_go/acpi-N3CN39WW/wmi/05901221-D566-11D1-B2F0-00A0C9062910-21.txt
[lgo-26]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/legion_go/acpi-N3CN26WW/decoded/dsdt.dsl
[lgo-28]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/legion_go/acpi-N3CN28WW/decoded/dsdt.dsl
[lgo-29]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/legion_go/acpi-N3CN29WW/decoded/dsdt.dsl
[lgo-39]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/legion_go/acpi-N3CN39WW/decoded/dsdt.dsl
[lgos-dmi]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/legion_go_s/dmi.txt
[lgos-16]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/legion_go_s/acpi/QCCN16WW/decoded/dsdt.dsl
[lgos-17]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/legion_go_s/acpi/QCCN17WW-query-rename/decoded/dsdt.dsl
[ally]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/rog_ally/acpi/decoded/dsdt.dsl
[allyx]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/ally_x/decoded/dsdt.dsl
[xallyx]: https://github.com/hhd-dev/hwinfo/blob/d9508123/devices/xbox_ally_x/decoded/dsdt.dsl
[gh]: https://github.com/seerge/g-helper/tree/f4b1435f
[gh-acpi]: https://github.com/seerge/g-helper/blob/f4b1435f/app/AsusACPI.cs
[gh-hw]: https://github.com/seerge/g-helper/blob/f4b1435f/app/HardwareControl.cs
[gh-fans]: https://github.com/seerge/g-helper/blob/f4b1435f/app/Fans.cs
[gh-mode]: https://github.com/seerge/g-helper/blob/f4b1435f/app/Mode/ModeControl.cs
[gh-svc]: https://github.com/seerge/g-helper/blob/f4b1435f/app/Helpers/AsusService.cs
[gh-manifest]: https://github.com/seerge/g-helper/blob/f4b1435f/app/app.manifest
[gh-req]: https://github.com/seerge/g-helper/wiki/Requirements
[gh-faq]: https://github.com/seerge/g-helper/wiki/FAQ
[gh-2272]: https://github.com/seerge/g-helper/discussions/2272
[hc]: https://github.com/Valkirie/HandheldCompanion/tree/ed6bc515
[hc-idevice]: https://github.com/Valkirie/HandheldCompanion/blob/ed6bc515/HandheldCompanion/Devices/IDevice.cs
[hc-lgo]: https://github.com/Valkirie/HandheldCompanion/blob/ed6bc515/HandheldCompanion/Devices/Lenovo/LegionGo.cs
[hc-lgo2]: https://github.com/Valkirie/HandheldCompanion/blob/ed6bc515/HandheldCompanion/Devices/Lenovo/LegionGoTablet2.cs
[hc-fantable]: https://github.com/Valkirie/HandheldCompanion/blob/ed6bc515/HandheldCompanion/Devices/Lenovo/FanTable.cs
[hc-ally]: https://github.com/Valkirie/HandheldCompanion/blob/ed6bc515/HandheldCompanion/Devices/ASUS/ROGAlly.cs
[hc-asus]: https://github.com/Valkirie/HandheldCompanion/blob/ed6bc515/HandheldCompanion/Devices/ASUS/AsusACPI.cs
[hc-ls-watcher]: https://github.com/Valkirie/HandheldCompanion/blob/ed6bc515/HandheldCompanion/Watchers/LegionSpaceWatcher.cs
[hc-ally-watcher]: https://github.com/Valkirie/HandheldCompanion/blob/ed6bc515/HandheldCompanion/Watchers/RogAllySpaceWatcher.cs
[hc-wiki]: https://github.com/Valkirie/HandheldCompanion/wiki/Legion-Go
[hhd]: https://github.com/hhd-dev/hhd/tree/144dd638
[hhd-lenovo]: https://github.com/hhd-dev/hhd/blob/144dd638/src/adjustor/core/lenovo.py
[hhd-lenovo-drv]: https://github.com/hhd-dev/hhd/blob/144dd638/src/adjustor/drivers/lenovo/__init__.py
[hhd-lenovo-yml]: https://github.com/hhd-dev/hhd/blob/144dd638/src/adjustor/drivers/lenovo/settings.yml
[hhd-asus]: https://github.com/hhd-dev/hhd/blob/144dd638/src/adjustor/drivers/asus/__init__.py
[lgr]: https://github.com/aarron-lee/LegionGoRemapper/tree/6ea20449
[lgr-space]: https://github.com/aarron-lee/LegionGoRemapper/blob/6ea20449/py_modules/legion_space.py
[lgc]: https://github.com/terrornoize/LegionGoControl/tree/33ef5679
[lgc-cal]: https://github.com/terrornoize/LegionGoControl/blob/33ef5679/FAN_CALIBRATION.md
[llt]: https://github.com/BartoszCichecki/LenovoLegionToolkit/tree/63c17302
[llt-fan]: https://github.com/BartoszCichecki/LenovoLegionToolkit/blob/63c17302/LenovoLegionToolkit.Lib/System/Management/WMI.LenovoFanMethod.cs
[llg]: https://github.com/corando98/LLG_Dev_scripts/blob/main/wmi_interface.md
[k-asus]: https://git.kernel.org/pub/scm/linux/kernel/git/torvalds/linux.git/plain/drivers/platform/x86/asus-wmi.c
[k-gamezone]: https://git.kernel.org/pub/scm/linux/kernel/git/torvalds/linux.git/plain/drivers/platform/x86/lenovo/wmi-gamezone.c
[k-gamezone-doc]: https://docs.kernel.org/wmi/devices/lenovo-wmi-gamezone.html
[k-other-doc]: https://docs.kernel.org/wmi/devices/lenovo-wmi-other.html
[lego2]: https://github.com/Rodpad/LeGo2-Fan-Control
[ub-3265]: https://universal-blue.discourse.group/t/why-is-my-custom-fan-curve-not-working/3265
[ub-11666]: https://universal-blue.discourse.group/t/legion-go-2-fan-control/11666
[lkml]: https://lkml.iu.edu/hypermail/linux/kernel/2605.1/10865.html
[ally-user]: https://answeroverflow.com/m/1312411440514338907
