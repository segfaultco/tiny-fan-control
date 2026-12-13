using FanControl.Core.Hardware;
using FanControl.Hardware.Asus;
using FanControl.Hardware.Dell;
using FanControl.Hardware.Framework;
using FanControl.Hardware.Lenovo;
using FanControl.Hardware.Lhm;
using FanControl.Hardware.Platform;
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
        Assert.Equal(new LhmOptions(), Backend<LhmBackend>([]).Options);
    }

    [Fact]
    public void AddHardwareBackends_ReadsTheLibreHardwareMonitorGroupsFromConfiguration()
    {
        var backend = Backend<LhmBackend>(new()
        {
            ["FanControl:Backends:lhm:Gpu"] = "false",
            ["FanControl:Backends:lhm:Controller"] = "false",
        });

        Assert.Equal(new LhmOptions { Gpu = false, Controller = false }, backend.Options);
    }

    [Fact]
    public void AddHardwareBackends_SimulatesTheMachineOnlyWhenAskedTo()
    {
        Assert.False(HardwareBackends.IsSimulated(Configuration([])));

        Assert.IsType<SimulatedBackend>(Assert.Single(Backends(new() { ["FanControl:Backends:sim:Enabled"] = "true" })));
    }

    /// <summary>They have never run on a device, so only the user may turn them on.</summary>
    [Fact]
    public void AddHardwareBackends_KeepsTheHandheldsOffByDefault()
    {
        Assert.False(Backend<LegionGoBackend>([]).Options.Experimental);
        Assert.False(Backend<AllyBackend>([]).Options.Experimental);
    }

    [Fact]
    public void AddHardwareBackends_LetsTheUserTurnOnAnUntestedDell()
    {
        Assert.False(Backend<DellBackend>([]).Options.Experimental);
        Assert.True(Backend<DellBackend>(new() { ["FanControl:Backends:dell-wmi:Experimental"] = "true" }).Options.Experimental);
    }

    [Fact]
    public void AddHardwareBackends_LetsTheUserTurnOnAHandheld()
    {
        Dictionary<string, string?> settings = new() { ["FanControl:Backends:asus-atk:Experimental"] = "true" };

        Assert.True(Backend<AllyBackend>(settings).Options.Experimental);
        Assert.False(Backend<LegionGoBackend>(settings).Options.Experimental);
    }

    /// <summary>Nobody has run it on a Framework yet, so only the user may turn it on.</summary>
    [Fact]
    public void AddHardwareBackends_LetsTheUserTurnOnAFramework()
    {
        Assert.False(Backend<FrameworkBackend>([]).Options.Experimental);
        Assert.True(Backend<FrameworkBackend>(new() { ["FanControl:Backends:framework-ec:Experimental"] = "true" }).Options.Experimental);
    }

    private static T Backend<T>(Dictionary<string, string?> settings) where T : IHardwareBackend =>
        Assert.Single(Backends(settings).OfType<T>());

    private static IHardwareBackend[] Backends(Dictionary<string, string?> settings)
    {
        using var services = new ServiceCollection().AddLogging().AddHardwareBackends(Configuration(settings)).BuildServiceProvider();
        return services.GetServices<IHardwareBackend>().ToArray();
    }

    private static IConfiguration Configuration(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
}
