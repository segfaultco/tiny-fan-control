# To do

## To confirm on a device

- **Desktop board (Super I/O).** Check that the first takeover starts at 100 %, a lost write is repeated, and repeated
  failures mark the fan as degraded.
- **NVIDIA desktop GPU.** Verify that the published service reads the fan speed, drives the fan and returns it to firmware.
- **[Legion Go and ROG Ally](.issue/hw/handhelds.md#3-open-questions).** Check the firmware behavior on each handheld.
- **[Framework](.issue/hw/framework.md#to-verify-on-a-framework).** Verify the EC protocol on a laptop.
- **[ThinkPad](.issue/hw/thinkpad.md#still-open).** Run the app's "Find fan controls" on a ThinkPad. Validate reads and
  control separately for the X1 Carbon Gen 8 and its BIOS before adding an `EcValidation` to skip discovery.
- **Microsoft Entra ID.** On a joined PC, start an update from the app and check that it reopens in the tray.

## Known bugs

- **After a crash, a motherboard fan that is released keeps its last speed.** When the service hangs or is killed, the next
  run finds that speed in the chip, and LibreHardwareMonitor takes it for the firmware's own setting. Curves take their fans
  over again, so it shows only when a fan is released after that, by Auto, a deleted or failing curve or an uninstall, and
  lasts until the PC restarts. The log still says that a failed curve's fans are under firmware control. Not seen on a real
  desktop yet; if it is, remember the driven fans across a crash, and release those left behind to 100 % until the restart.
  Closing LibreHardwareMonitor would put the old speed back.

## Waiting for a release

Once a stable `Microsoft.WindowsAppSDK` includes [the WinUI fix](https://github.com/microsoft/microsoft-ui-xaml/pull/13011)
for [#11099](https://github.com/microsoft/microsoft-ui-xaml/issues/11099), upgrade and remove the `Wait` override and
`SetWaitNotificationRequired` call from `UiThreadContext`. Check for startup crashes on GitHub's runners over about
1,000 launches, reinstalling the MSI before each launch.

## More laptops

Each needs a device.

- **Vendor interfaces.** Try Legion laptops (`LENOVO_FAN_METHOD` and Gamezone WMI), Alienware and Dell G series (AWCC),
  HP WMI thermal profiles, ASUS laptop ATK and MSI's EC map. Check whether PawnIO can reach Dell's SMM interface.
- **Thermal modes.** Try ThinkPad DYTC and other modes where the fan itself can't be driven.
