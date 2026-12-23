using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TinyFanControl.Service.Updates;
using Xunit;

namespace TinyFanControl.Service.Tests.Updates;

public sealed class UpdateServicesTests
{
    /// <summary>A typo in one would only show once a release has to be signed with it.</summary>
    [Fact]
    public void TrustedKeys_AreAKeyInUseAndASpare()
    {
        Assert.Equal(2, UpdateServices.TrustedKeys.Distinct().Count());
        Assert.All(UpdateServices.TrustedKeys, key =>
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            Assert.Equal(ECCurve.NamedCurves.nistP256.Oid.Value, ecdsa.ExportParameters(includePrivateParameters: false).Curve.Oid.Value);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a key to rehearse a release with")]
    public void AddUpdates_RegistersOneUpdater(string? rehearsalKey)
    {
        var services = Services(new()
        {
            ["TinyFanControl:Updates:TrustedKey"] = rehearsalKey,
            ["TinyFanControl:DataFolder"] = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), // not there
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
