using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Asus;
using TinyFanControl.Hardware.Dell;
using TinyFanControl.Hardware.Ec.Discovery;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Framework;
using TinyFanControl.Hardware.Lenovo;
using TinyFanControl.Hardware.Lhm;
using TinyFanControl.Hardware.Platform;
using TinyFanControl.Hardware.Simulation;
using Xunit;

namespace TinyFanControl.Service.Tests;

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
            ["TinyFanControl:Backends:lhm:Gpu"] = "false",
            ["TinyFanControl:Backends:lhm:Controller"] = "false",
        });

        Assert.Equal(new LhmOptions { Gpu = false, Controller = false }, backend.Options);
    }

    [Fact]
    public void AddHardwareBackends_SimulatesTheMachineOnlyWhenAskedTo()
    {
        Assert.False(HardwareBackends.IsSimulated(Configuration([])));

        Assert.IsType<SimulatedBackend>(Assert.Single(Backends(new() { ["TinyFanControl:Backends:sim:Enabled"] = "true" })));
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
        Assert.True(Backend<DellBackend>(new() { ["TinyFanControl:Backends:dell-wmi:Experimental"] = "true" }).Options.Experimental);
    }

    /// <summary>Nobody has run it on a Framework yet, so only the user may turn it on.</summary>
    [Fact]
    public void AddHardwareBackends_LetsTheUserTurnOnAFramework()
    {
        Assert.False(Backend<FrameworkBackend>([]).Options.Experimental);
        Assert.True(Backend<FrameworkBackend>(new() { ["TinyFanControl:Backends:framework-ec:Experimental"] = "true" }).Options.Experimental);
    }

    /// <summary>No profile was tested on a device yet, so only the user may turn it on.</summary>
    [Fact]
    public void AddHardwareBackends_LetsTheUserTurnOnTheEmbeddedController()
    {
        Assert.False(Backend<EcBackend>([]).Options.Experimental);
        Assert.True(Backend<EcBackend>(new() { ["TinyFanControl:Backends:ec:Experimental"] = "true" }).Options.Experimental);
    }

    [Fact]
    public void AddHardwareBackends_LetsTheUserTurnOnAHandheld()
    {
        Dictionary<string, string?> settings = new() { ["TinyFanControl:Backends:asus-atk:Experimental"] = "true" };

        Assert.True(Backend<AllyBackend>(settings).Options.Experimental);
        Assert.False(Backend<LegionGoBackend>(settings).Options.Experimental);
    }

    [Fact]
    public void AddHardwareBackends_LooksForFanControlsOnlyOnTheRealMachine()
    {
        Assert.IsType<EcDiscovery>(Discovery([]));
        Assert.Null(Discovery(new() { ["TinyFanControl:Backends:sim:Enabled"] = "true" }));
    }

    [Fact]
    public void HandBackAfterCrashedTest_DoesNothingOnTheSimulatedMachine()
    {
        Assert.Null(HardwareBackends.HandBackAfterCrashedTest(Configuration(new() { ["TinyFanControl:Backends:sim:Enabled"] = "true" })));
    }

    [Fact]
    public void HandBackAfterCrashedTest_DoesNothingWhenNoTestWasCutShort()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tinyfancontrol-tests", Guid.NewGuid().ToString("N"));

        Assert.Null(HardwareBackends.HandBackAfterCrashedTest(Configuration(new() { ["TinyFanControl:DataFolder"] = folder })));
        Assert.False(Directory.Exists(folder));
    }

    private static IFanDiscovery? Discovery(Dictionary<string, string?> settings)
    {
        using var services = new ServiceCollection().AddLogging().AddHardwareBackends(Configuration(settings)).BuildServiceProvider();
        return services.GetService<IFanDiscovery>();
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
