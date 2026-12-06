using FanControl.Core.Hardware;
using FanControl.Hardware.Simulation;

namespace FanControl.Hardware.Tests;

public sealed class SimulatedBackendContractTests : BackendContractTests
{
    private readonly SimulatedBackend machine = new(
        [new SimulatedSensor("cpu", 45f), new SimulatedSensor("gpu", 60f)],
        [new SimulatedFan("case") { Rpm = 900f }, new SimulatedFan("pump") { Rpm = 2400f, IsControllable = false }]);

    protected override IHardwareBackend Backend => machine;

    protected override int DeviceGroups => 1;

    protected override int Reads => machine.Reads;

    protected override int Writes => machine.Writes;

    protected override bool IsUnderFirmwareControl(string fanId) =>
        machine.Fans.Single(fan => $"sim:{fan.LocalId}" == fanId).Duty is null;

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
