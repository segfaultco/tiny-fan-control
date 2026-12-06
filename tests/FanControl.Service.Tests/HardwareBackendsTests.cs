using FanControl.Core.Hardware;
using FanControl.Hardware.Lhm;
using FanControl.Hardware.Simulation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FanControl.Service.Tests;

public sealed class HardwareBackendsTests
{
    [Fact]
    public void AddHardwareBackends_OpensEveryLibreHardwareMonitorGroupByDefault()
    {
        Assert.Equal(new LhmOptions(), Assert.IsType<LhmBackend>(BackendFrom([])).Options);
    }

    [Fact]
    public void AddHardwareBackends_ReadsTheLibreHardwareMonitorGroupsFromConfiguration()
    {
        var backend = BackendFrom(new()
        {
            ["FanControl:Backends:lhm:Gpu"] = "false",
            ["FanControl:Backends:lhm:Controller"] = "false",
        });

        Assert.Equal(new LhmOptions { Gpu = false, Controller = false }, Assert.IsType<LhmBackend>(backend).Options);
    }

    [Fact]
    public void AddHardwareBackends_SimulatesTheMachineOnlyWhenAskedTo()
    {
        Assert.False(HardwareBackends.IsSimulated(Configuration([])));

        var backend = BackendFrom(new() { ["FanControl:Backends:sim:Enabled"] = "true" });

        Assert.Equal(SimulatedBackend.BackendId, Assert.IsType<SimulatedBackend>(backend).Id);
    }

    private static IHardwareBackend BackendFrom(Dictionary<string, string?> settings)
    {
        using var services = new ServiceCollection().AddHardwareBackends(Configuration(settings)).BuildServiceProvider();
        return Assert.Single(services.GetServices<IHardwareBackend>());
    }

    private static IConfiguration Configuration(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
}
