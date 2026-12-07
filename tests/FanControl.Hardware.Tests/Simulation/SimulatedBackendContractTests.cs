using FanControl.Core.Hardware;
using FanControl.Hardware.Simulation;

namespace FanControl.Hardware.Tests.Simulation;

public sealed class SimulatedBackendContractTests : BackendContractTests
{
    private readonly SimulatedBackend machine = new(
        [new SimulatedSensor("cpu", 45f), new SimulatedSensor("gpu", 60f)],
        [
            new SimulatedFan("case") { Control = SimulatedControl.Duty, Rpm = 900f },
            new SimulatedFan("cpu-fan") { Control = SimulatedControl.Levels, Rpm = 1400f },
            new SimulatedFan("gpu-fan") { Control = SimulatedControl.FirmwareCurve, Rpm = 1800f },
            new SimulatedFan("exhaust") { Control = SimulatedControl.Boost, Rpm = 1100f },
            new SimulatedFan("pump") { Control = SimulatedControl.None, Rpm = 2400f },
        ],
        ["Quiet", "Balanced"]);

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
