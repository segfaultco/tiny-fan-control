using System.Reflection;
using System.Runtime.CompilerServices;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.App.Tests.Control;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Lhm;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lhm;

/// <summary>
/// LibreHardwareMonitor's own Super I/O class over a made-up chip, because what it does with a reading the chip doesn't give
/// is what these tests are about: it keeps the old one.
/// </summary>
public sealed class SuperIoReadingTests
{
    private readonly FakeSuperIo chip = FakeSuperIo.Create();
    private readonly ManualTime time = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A probe on a board's header whose cable comes loose: a curve that kept the old reading would never speed its fans up.</summary>
    [Fact]
    public async Task ATemperatureTheChipNoLongerGives_ReadsAsNone()
    {
        using var session = Open();
        var probe = session.TemperatureSensors[0];
        await UpdateForAsync(session, TimeSpan.FromSeconds(4));
        Assert.Equal(40f, probe.CurrentTemperature);

        chip.Temperatures[0] = null;
        await UpdateForAsync(session, TimeSpan.FromSeconds(20));

        Assert.Null(probe.CurrentTemperature);
        Assert.Equal(35f, session.TemperatureSensors[1].CurrentTemperature);

        chip.Temperatures[0] = 55f;
        await UpdateForAsync(session, TimeSpan.FromSeconds(2));
        Assert.Equal(55f, probe.CurrentTemperature);
    }

    /// <summary>A reading missed now and then must not make the fans go back and forth between their curve and the firmware.</summary>
    [Fact]
    public async Task ATemperatureTheChipMissesForAMoment_StaysAsItWas()
    {
        using var session = Open();
        for (var round = 0; round < 5; round++)
        {
            chip.Temperatures[0] = 40f;
            await UpdateForAsync(session, TimeSpan.FromSeconds(4));
            chip.Temperatures[0] = null;
            await UpdateForAsync(session, TimeSpan.FromSeconds(8));

            Assert.Equal(40f, session.TemperatureSensors[0].CurrentTemperature);
        }
    }

    /// <summary>However rarely its curve reads it, one missed reading is no reason to give the fans up.</summary>
    [Fact]
    public async Task ATemperatureMissedOnce_StaysAsItWasUntilTheNextRead()
    {
        using var session = Open();
        await UpdateForAsync(session, TimeSpan.FromSeconds(4));
        time.Advance(TimeSpan.FromSeconds(60));

        chip.Temperatures[0] = null;
        await UpdateForAsync(session, TimeSpan.FromSeconds(2));

        Assert.Equal(40f, session.TemperatureSensors[0].CurrentTemperature);
    }

    [Fact]
    public async Task ASpeedTheChipNoLongerGives_ReadsAsNone()
    {
        using var session = Open();
        await UpdateForAsync(session, TimeSpan.FromSeconds(4));
        Assert.Equal(900f, session.Fans[0].CurrentSpeed);

        chip.Fans[0] = null;
        await UpdateForAsync(session, TimeSpan.FromSeconds(20));

        Assert.Null(session.Fans[0].CurrentSpeed);
    }

    private LhmSession Open() => new([chip.Hardware], () => { }, _ => false, time, NullLogger.Instance);

    /// <summary>Reads everything every 2 s, as the service does.</summary>
    private async Task UpdateForAsync(LhmSession session, TimeSpan duration)
    {
        for (var passed = TimeSpan.Zero; passed < duration; passed += TimeSpan.FromSeconds(2))
        {
            time.Advance(TimeSpan.FromSeconds(2));
            await session.UpdateAsync(ReadScope.All, Token);
            foreach (var sensor in session.TemperatureSensors)
                await sensor.Refresh(Token);
            foreach (var fan in session.Fans)
                await fan.Refresh(Token);
        }
    }

    /// <summary>What LibreHardwareMonitor's internal <c>ISuperIO</c> asks a chip. Nothing here reaches real hardware.</summary>
    public class FakeSuperIo : DispatchProxy
    {
        private const string Namespace = "LibreHardwareMonitor.Hardware.Motherboard.";

        public float?[] Temperatures { get; } = [40f, 35f];

        public float?[] Fans { get; } = [900f];

        internal IHardware Hardware { get; private set; } = null!;

        public static FakeSuperIo Create()
        {
            var chip = (FakeSuperIo)Create(TypeOf("Lpc.ISuperIO"), typeof(FakeSuperIo));
            chip.Hardware = (IHardware)Activator.CreateInstance(
                TypeOf("SuperIOHardware"),
                RuntimeHelpers.GetUninitializedObject(TypeOf("Motherboard")),
                chip,
                Enum.Parse(TypeOf("Manufacturer"), "Unknown"),
                Enum.Parse(TypeOf("Model"), "Unknown"),
                new LhmSettings(),
                0)!;
            return chip;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_Chip" => Enum.Parse(targetMethod.ReturnType, "IT8688E"),
            "get_Temperatures" => Temperatures,
            "get_Fans" => Fans,
            "get_Controls" or "get_Voltages" => Array.Empty<float?>(),
            _ => null,
        };

        private static Type TypeOf(string name) => typeof(Computer).Assembly.GetType(Namespace + name, throwOnError: true)!;
    }
}
