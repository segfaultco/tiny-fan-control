using LibreHardwareMonitor.Hardware;
using TinyFanControl.Core.Hardware;

namespace TinyFanControl.Hardware.Tests.Lhm;

public sealed class LhmBackendContractTests : BackendContractTests
{
    private readonly FakeDesktop desktop = new();

    protected override IHardwareBackend Backend => desktop.Backend;

    /// <summary>The Super I/O chip and the CPU. The motherboard itself has no devices, so it is never read.</summary>
    protected override int DeviceGroups => 2;

    protected override int Reads => desktop.Chips.Sum(chip => chip.Updates);

    protected override int Writes => desktop.Controls.Sum(control => control.Writes);

    protected override bool IsUnderFirmwareControl(string fanId) =>
        desktop.Controls
            .Single(control => $"lhm:{control.Identifier}" == fanId.Replace("/fan/", "/control/"))
            .ControlMode != ControlMode.Software;

    protected override void LoseEveryReading()
    {
        foreach (var sensor in desktop.Sensors)
        {
            sensor.Value = null;
        }
    }
}
