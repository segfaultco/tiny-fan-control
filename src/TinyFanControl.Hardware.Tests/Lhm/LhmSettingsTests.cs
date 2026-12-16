using TinyFanControl.Hardware.Lhm;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lhm;

public sealed class LhmSettingsTests
{
    [Fact]
    public void GetValue_GivesFullSpeedForAControlNobodyWrote()
    {
        var settings = new LhmSettings();

        Assert.Equal("100", settings.GetValue("/lpc/nct6798d/0/control/1/control/value", "0"));
        Assert.Equal("100", settings.GetValue("/gpu-nvidia/0/control/0/control/value", "0"));
    }

    [Fact]
    public void GetValue_GivesTheDefaultForEverythingElse()
    {
        var settings = new LhmSettings();

        Assert.Equal("-1", settings.GetValue("/lpc/nct6798d/0/control/1/control/mode", "-1"));
        Assert.Equal("CPU Core #1", settings.GetValue("/intelcpu/0/temperature/1/name", "CPU Core #1"));
    }

    [Fact]
    public void GetValue_GivesWhatWasSet()
    {
        var settings = new LhmSettings();

        settings.SetValue("/lpc/nct6798d/0/control/1/control/value", "35");

        Assert.True(settings.Contains("/lpc/nct6798d/0/control/1/control/value"));
        Assert.Equal("35", settings.GetValue("/lpc/nct6798d/0/control/1/control/value", "0"));

        settings.Remove("/lpc/nct6798d/0/control/1/control/value");
        Assert.Equal("100", settings.GetValue("/lpc/nct6798d/0/control/1/control/value", "0"));
    }
}
