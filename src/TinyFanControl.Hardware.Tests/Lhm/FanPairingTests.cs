using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Lhm;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lhm;

/// <summary>
/// Which output of a made-up chip each fan drives, with LibreHardwareMonitor's own tables of what the boards' headers are
/// called: only those say which control belongs to which fan.
/// </summary>
public sealed class FanPairingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    // Boards that cross the numbers of the speeds and the outputs.
    [InlineData("ASUS", "P8P67", "NCT6776F", "Chassis Fan #1", 2)]
    [InlineData("ASUS", "P8P67", "NCT6776F", "Chassis Fan #2", 0)]
    [InlineData("ASUS", "P8P67", "NCT6776F", "CPU Fan", 1)]
    [InlineData("ASRock", "B85M_DGS", "NCT6776F", "Chassis Fan #1", 2)]
    [InlineData("Gigabyte", "B75M_D3H", "IT8728F", "CPU Fan", 2)]
    // Boards whose controls are not all named after a fan, so that the number decides.
    [InlineData("ASRock", "AOD790GX_128M", "W83627EHF", "CPU Fan", 0)]
    [InlineData("ASUS", "PRIME_X370_PRO", "IT8665E", "AIO Pump", 3)]
    public async Task AFan_DrivesTheOutputThatBelongsToIt(string manufacturer, string model, string chipName, string fanName, int output)
    {
        var chip = FakeSuperIo.Create(manufacturer, model, chipName, fans: 5, controls: 5);
        using var session = Open(chip);

        var controller = Assert.IsType<DutyController>(FanNamed(session, fanName).FanController);
        await controller.AcquireAsync(Token);
        await controller.SetDutyAsync(40, Token);

        Assert.Equal([output], chip.WrittenOutputs.Distinct());
    }

    /// <summary>The control with its number belongs to a chassis fan, so nothing drives it.</summary>
    [Fact]
    public void AFanWhoseNumberIsAnotherFansControl_IsOnlyRead()
    {
        using var session = Open(FakeSuperIo.Create("ASUS", "P8P67", "NCT6776F", fans: 5, controls: 3));

        Assert.Null(FanNamed(session, "Power Fan").FanController);
    }

    /// <summary>LibreHardwareMonitor numbers them by the driver's cooler id, but names them by their place in each list.</summary>
    [Fact]
    public void AnNvidiaFan_IsDrivenByTheControlWithItsNumber_WhateverTheNames()
    {
        var gpu = new FakeHardware(HardwareType.GpuNvidia, "NVIDIA GeForce", "gpu-nvidia", "0");
        gpu.AddSensor(SensorType.Fan, "fan", 1, 900f, "GPU Fan 1");
        gpu.AddSensor(SensorType.Fan, "fan", 2, 900f, "GPU Fan 2");
        gpu.AddSensor(SensorType.Control, "control", 2, 50f, "GPU Fan 1");
        gpu.AddSensor(SensorType.Control, "control", 1, 50f, "GPU Fan 2");
        using var session = Open(gpu);

        Assert.Equal("lhm:/gpu-nvidia/0/control/1", FanNamed(session, "GPU Fan 1").FanController?.Id);
        Assert.Equal("lhm:/gpu-nvidia/0/control/2", FanNamed(session, "GPU Fan 2").FanController?.Id);
    }

    private static LhmSession Open(FakeSuperIo chip) => Open(chip.Hardware);

    private static LhmSession Open(IHardware hardware) => new([hardware], () => { }, _ => false, TimeProvider.System, NullLogger.Instance);

    private static FanDevice FanNamed(LhmSession session, string name) =>
        Assert.Single(session.Fans, fan => fan.Name.EndsWith($" - {name}", StringComparison.Ordinal));
}
