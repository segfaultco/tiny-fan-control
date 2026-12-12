using FanControl.Service.Updates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace FanControl.Service.Tests.Updates;

public sealed class UpdateServicesTests
{
    /// <summary>Until the repository is public and the first key is trusted.</summary>
    [Fact]
    public void AddUpdates_RegistersNothingWithoutATrustedKey()
    {
        Assert.Empty(Services([]));
        Assert.Empty(Services(new() { ["FanControl:Updates:FeedUrl"] = "https://example.com/release.json" }));
        Assert.Empty(Services(new() { ["FanControl:Updates:TrustedKey"] = "" }));
    }

    [Fact]
    public void AddUpdates_RegistersOneUpdaterWithATrustedKey()
    {
        var services = Services(new()
        {
            ["FanControl:Updates:TrustedKey"] = "a key",
            ["FanControl:DataFolder"] = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), // not there
        });

        using var provider = services.AddLogging().BuildServiceProvider();

        var worker = provider.GetRequiredService<UpdateWorker>();
        Assert.Same(worker, Assert.Single(provider.GetServices<IHostedService>()));
        Assert.Equal((3, true), (worker.Status.CurrentVersion.Split('.').Length, worker.Status.AutomaticChecks));
    }

    private static ServiceCollection Services(Dictionary<string, string?> settings)
    {
        var services = new ServiceCollection();
        services.AddUpdates(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services;
    }
}
