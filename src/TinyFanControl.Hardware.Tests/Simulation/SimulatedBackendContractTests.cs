using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Simulation;

namespace TinyFanControl.Hardware.Tests.Simulation;

public sealed class SimulatedBackendContractTests : BackendContractTests
{
    private readonly SimulatedBackend machine = SimulatedBackend.CreateShowcase();

    protected override IHardwareBackend Backend => machine;

    protected override int DeviceGroups => 1;

    protected override int Reads => machine.Reads;

    protected override int Writes => machine.Writes;

    protected override bool IsUnderFirmwareControl(string fanId) =>
        machine.Fans.Single(fan => $"sim:{fan.LocalId}" == fanId).IsAuto;

    protected override void LoseEveryReading()
    {
        foreach (var sensor in machine.Sensors)
        {
            sensor.Temperature = null;
        }

        foreach (var fan in machine.Fans)
        {
            fan.Rpm = null;
        }
    }
}
