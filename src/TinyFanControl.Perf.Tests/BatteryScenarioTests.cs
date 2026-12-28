using TinyFanControl.Perf.Scenarios;
using Xunit;
using static TinyFanControl.Perf.Scenarios.BatteryScenario;

namespace TinyFanControl.Perf.Tests;

public sealed class BatteryScenarioTests
{
    private static BatteryState Reading => new() { Present = 1, Discharging = 1, Rate = -12000 };

    [Fact]
    public void IntegratesSignedMilliwattsOverActualIntervals()
    {
        var discharge = new Discharge();
        Assert.Null(discharge.Sample(Reading, TimeSpan.FromSeconds(1)));
        Assert.Null(discharge.Sample(Reading with { Rate = -6000 }, TimeSpan.FromSeconds(5)));
        Assert.Null(discharge.Sample(Reading with { Rate = -6000 }, TimeSpan.FromSeconds(11)));

        Assert.Equal(3, discharge.Samples);
        Assert.Equal(TimeSpan.FromSeconds(10), discharge.Elapsed);
        Assert.Equal(0.02, discharge.WattHours, 8);
        Assert.Equal(7.2, discharge.AverageWatts, 8);
    }

    [Fact]
    public void RejectsInvalidReadingsEvenMidRun()
    {
        BatteryState[] invalid =
        [
            Reading with { Present = 0 },
            Reading with { AcOnline = 1 },
            Reading with { Charging = 1 },
            Reading with { Discharging = 0 },
            Reading with { Tag = 1 },
            Reading with { Rate = 0 },
            Reading with { Rate = 12000 },
            Reading with { Rate = -1 },
            Reading with { Rate = int.MinValue },
        ];
        foreach (var state in invalid)
        {
            var discharge = new Discharge();
            Assert.Null(discharge.Sample(Reading, TimeSpan.Zero));
            Assert.NotNull(discharge.Sample(state, TimeSpan.FromSeconds(5)));
            Assert.Equal(0, discharge.WattHours);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void RejectsInterruptedSampling(int seconds)
    {
        var discharge = new Discharge();
        Assert.Null(discharge.Sample(Reading, TimeSpan.Zero));
        Assert.NotNull(discharge.Sample(Reading, TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public async Task RejectsShortWindowsBeforeQueryingWindows() =>
        await Assert.ThrowsAsync<UsageException>(() =>
            new BatteryScenario().RunAsync(new Options(["--seconds", "299"]), new Report()));
}
