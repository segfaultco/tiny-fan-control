using Microsoft.Extensions.Hosting.WindowsServices;
using TinyFanControl.App;
using TinyFanControl.App.Persistence;
using TinyFanControl.Service.Updates;

namespace TinyFanControl.Service;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class Program
{
    public static async Task Main(string[] args)
    {
        using var singleInstance = new Mutex(false, @"Local\TinyFanControlDaemon");

        if (!Own(singleInstance))
        {
            return;
        }

        var builder = Host.CreateApplicationBuilder(args);

        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = "TinyFanControlService";
        });

        if (WindowsServiceHelpers.IsWindowsService())
        {
            // Replaces the lifetime AddWindowsService registered, to hear about sleep and wake.
            builder.Services.AddSingleton<IHostLifetime, PowerAwareServiceLifetime>();

            // Not when a developer or a benchmark runs it: there is no install to update.
            builder.Services.AddUpdates(builder.Configuration);
        }

        builder.Services.AddHardwareBackends(builder.Configuration);
        // A simulated machine keeps its own state, so trying it never touches the curves of the real one.
        var stateFileName = HardwareBackends.IsSimulated(builder.Configuration)
            ? "tinyfancontrol-state.simulation.json"
            : TinyFanControlAppPersister.StateFileName;
        var statePath = builder.Configuration["TinyFanControl:StatePath"] ?? DataFolder.PathOf(builder.Configuration, stateFileName);
        builder.Services.AddSingleton<ITinyFanControlPersister>(services =>
            new TinyFanControlAppPersister(statePath, services.GetRequiredService<ILogger<TinyFanControlAppPersister>>()));
        builder.Services.AddSingleton<ITinyFanControlApp, TinyFanControlApp>();
        builder.Services.AddSingleton<ClientActivity>();
        builder.Services.AddSingleton<PowerEvents>();

        builder.Services.AddHostedService<BackgroundDaemon>();
        builder.Services.AddHostedService<BackgroundGateway>();

        var host = builder.Build();

        // Now, because the host only does so after it told Windows that the service runs. An update that can't even load must
        // fail to start instead: Windows Installer then puts the old version back.
        _ = host.Services.GetServices<IHostedService>();

        // A discovery test that the service's end cut short may have left the fan at a fixed speed.
        if (HardwareBackends.HandBackAfterCrashedTest(builder.Configuration) is { } handBack)
        {
            var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Program));
            if (handBack.HandedBack)
                logger.LogWarning("A fan control test was cut short: {Outcome}", handBack.Message);
            else
                logger.LogError("A fan control test was cut short: {Outcome}", handBack.Message);
        }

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
