using System.Diagnostics;
using FanControl.Core.Hardware;
using FanControl.Hardware.Lhm;
using Xunit;

namespace FanControl.Hardware.Tests.Lhm;

/// <summary>
/// Reads this machine's real sensors, so runs only with <c>FANCONTROL_HARDWARE_TESTS=1</c>. Never acquires or writes
/// a fan, and asserts only what holds on any machine, elevated or not.
/// </summary>
[Collection<MetricsCollection>]
public sealed class RealHardwareTests : IClassFixture<RealHardware>
{
    private readonly IHardwareSession session;

    public RealHardwareTests(RealHardware hardware)
    {
        Assert.SkipUnless(hardware.Session is not null, $"Set {RealHardware.OptInVariable}=1 to read this machine's hardware.");
        session = hardware.Session;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UpdateAsync_ReadsEachChipOnce()
    {
        using var listener = new HardwareUpdateListener();

        await session.UpdateAsync(ReadScope.All, Token);

        Assert.All(listener.Updates, chip => Assert.Equal(1, chip.Value));
        Assert.All(
            session.TemperatureSensors,
            sensor => Assert.Contains(listener.Updates.Keys, chip => sensor.Id.StartsWith($"lhm:{chip}/")));
    }

    [Fact]
    public async Task UpdateAsync_ReadsOneChipForOneSensor()
    {
        var sensor = session.TemperatureSensors[0];
        using var listener = new HardwareUpdateListener();

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { sensor.Id }), Token);

        var chip = Assert.Single(listener.Updates);
        Assert.StartsWith($"lhm:{chip.Key}/", sensor.Id);
        Assert.Equal(1, chip.Value);
    }

    /// <summary>It costs 13 MB for readings nobody sees, so the project ships an empty file in its place.</summary>
    [Fact]
    public void OpenAsync_DoesNotLoadNvml()
    {
        using var process = Process.GetCurrentProcess();

        Assert.DoesNotContain(
            process.Modules.Cast<ProcessModule>(),
            module => string.Equals(module.ModuleName, "nvml.dll", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TemperatureSensors_ReadNothingOrAPlausibleTemperature()
    {
        await session.UpdateAsync(ReadScope.All, Token);

        Assert.NotEmpty(session.TemperatureSensors);
        foreach (var sensor in session.TemperatureSensors)
        {
            await sensor.Refresh(Token);
            Assert.True(sensor.CurrentTemperature is null or (> -40f and < 150f), $"{sensor.Id} reads {sensor.CurrentTemperature} °C.");
        }
    }
}

/// <summary>This machine's hardware, opened once for all its tests because that takes about a second.</summary>
public sealed class RealHardware : IAsyncLifetime
{
    public const string OptInVariable = "FANCONTROL_HARDWARE_TESTS";

    /// <summary>Gets the open hardware, or null when the tests were not opted into.</summary>
    public IHardwareSession? Session { get; private set; }

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable(OptInVariable) == "1")
        {
            Session = await new LhmBackend().OpenAsync(TestContext.Current.CancellationToken);
        }
    }

    public ValueTask DisposeAsync()
    {
        Session?.Dispose();
        return ValueTask.CompletedTask;
    }
}
