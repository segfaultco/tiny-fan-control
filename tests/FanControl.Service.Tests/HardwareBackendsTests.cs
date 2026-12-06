using FanControl.Core.Hardware;
using FanControl.Hardware.Lhm;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FanControl.Service.Tests;

public sealed class HardwareBackendsTests
{
    [Fact]
    public void AddHardwareBackends_OpensEveryLibreHardwareMonitorGroupByDefault()
    {
        Assert.Equal(new LhmOptions(), LhmOptionsFrom([]));
    }

    [Fact]
    public void AddHardwareBackends_ReadsTheLibreHardwareMonitorGroupsFromConfiguration()
    {
        var options = LhmOptionsFrom(new()
        {
            ["FanControl:Backends:lhm:Gpu"] = "false",
            ["FanControl:Backends:lhm:Controller"] = "false",
        });

        Assert.Equal(new LhmOptions { Gpu = false, Controller = false }, options);
    }

    private static LhmOptions LhmOptionsFrom(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        using var services = new ServiceCollection().AddHardwareBackends(configuration).BuildServiceProvider();
        return Assert.IsType<LhmBackend>(Assert.Single(services.GetServices<IHardwareBackend>())).Options;
    }
}
