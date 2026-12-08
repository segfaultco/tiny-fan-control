using FanControl.App;
using FanControl.App.Persistence;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace FanControl.Service;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class Program
{
    public static async Task Main(string[] args)
    {
        using var singleInstance = new Mutex(false, @"Local\FanControlDaemon");

        if (!Own(singleInstance))
        {
            return;
        }

        var builder = Host.CreateApplicationBuilder(args);

        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = "FanControlService";
        });

        // Replaces the lifetime AddWindowsService registered, to hear about sleep and wake.
        if (WindowsServiceHelpers.IsWindowsService())
            builder.Services.AddSingleton<IHostLifetime, PowerAwareServiceLifetime>();

        builder.Services.AddHardwareBackends(builder.Configuration);
        // A simulated machine keeps its own state, so trying it never touches the curves of the real one.
        var stateFileName = HardwareBackends.IsSimulated(builder.Configuration)
            ? "fan-control-state.simulation.json"
            : FanControlAppPersister.StateFileName;
        var statePath = builder.Configuration["FanControl:StatePath"] ?? DataFolder.PathOf(builder.Configuration, stateFileName);
        builder.Services.AddSingleton<IFanControlPersister>(services =>
            new FanControlAppPersister(statePath, services.GetRequiredService<ILogger<FanControlAppPersister>>()));
        builder.Services.AddSingleton<IFanControlApp, FanControlApp>();
        builder.Services.AddSingleton<ClientActivity>();
        builder.Services.AddSingleton<PowerEvents>();

        builder.Services.AddHostedService<BackgroundDaemon>();
        builder.Services.AddHostedService<BackgroundGateway>();

        var host = builder.Build();

        await host.RunAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Whether this is the only copy running. Waits for one that is stopping: Windows takes a service for stopped, and
    /// starts it again, before its process has ended.
    /// </summary>
    private static bool Own(Mutex singleInstance)
    {
        try
        {
            return singleInstance.WaitOne(TimeSpan.FromSeconds(10));
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }
}
