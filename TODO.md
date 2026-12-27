# To do

Only what is still open. When something is done, delete its entry: git history keeps the rest.

## To confirm on a device

- **Desktop board (Super I/O).** A lost write is written again, a fan that keeps losing it shows as degraded, and a
  takeover starts at 100 %.
- **NVIDIA desktop GPU.** The published service reads the fan's speed, drives it and hands it back. Under Native AOT this
  is only checked against native stubs: the test laptop's driver exposes no fan.
- **Ryzen.** The diagnostics say "Read directly from" the CPU, and no warning says its readings differ. Tested on fakes only:
  [cpu-temperatures.md](.issue/hw/cpu-temperatures.md#amd-zen-families-17h-19h-1ah).
- **Radeon.** The installed service on the tester's RX 9070 XT: [amd-adlx.md](.issue/hw/amd-adlx.md#still-open).
- **Legion Go and ROG Ally.** Tested on fakes only: [handhelds.md](.issue/hw/handhelds.md#3-open-questions).
- **Framework.** Tested on fakes only: [framework.md](.issue/hw/framework.md#to-verify-on-a-framework).
- **ThinkPad.** The built-in profile has no `EcValidation`, not even for the X1 Carbon Gen 8 that discovery works on, so
  every owner goes through discovery: [thinkpad.md](.issue/hw/thinkpad.md#still-open). The app's "Find fan controls"
  step has only run against the demo.
- **A PC joined to Microsoft Entra ID.** After an update from the app, the app is open again in the tray. Tested only with a
  made-up account, which Task Scheduler can't open it for.

## Known bugs

- **After a crash, a motherboard fan that is released keeps its last speed.** When the service hangs or is killed, the next
  run finds that speed in the chip, and LibreHardwareMonitor takes it for the firmware's own setting. Curves take their fans
  over again, so it shows only when a fan is released after that, by Auto, a deleted or failing curve or an uninstall, and
  lasts until the PC restarts. The log still says that a failed curve's fans are under firmware control. Not seen on a real
  desktop yet; if it is, remember the driven fans across a crash, and release those left behind to 100 % until the restart.
  Closing LibreHardwareMonitor would put the old speed back.

## Waiting for a release

- **Windows App SDK with a fix for [microsoft-ui-xaml#11099](https://github.com/microsoft/microsoft-ui-xaml/issues/11099).**
  WinUI ends the app when .NET handles messages while the UI thread waits for a lock, so `UiThreadContext` waits without
  handling them. Microsoft's fix, [#13011](https://github.com/microsoft/microsoft-ui-xaml/pull/13011), was merged on
  2026-12-15, after 2.7.2. Once a stable release has it, update `Microsoft.WindowsAppSDK` and take `Wait` and
  `SetWaitNotificationRequired` out of `UiThreadContext`. To check, open the app about a thousand times, and reinstall the
  MSI before each: without the workaround, 3 of 480 such starts crashed on GitHub's runners. Without an install just
  before them, none did.

## More laptops

None started; each needs a device.

- **Vendor interfaces**, which need no guessing: Legion (`LENOVO_FAN_METHOD` and Gamezone WMI), Alienware and Dell G
  series (AWCC), HP's WMI thermal profiles, ASUS ATK, MSI's EC map. Dell's SMM interface needs a PawnIO spike.
- **Thermal modes** where the fan itself can't be driven, such as DYTC on ThinkPads.
