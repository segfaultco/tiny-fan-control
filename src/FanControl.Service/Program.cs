using FanControl.App;
using FanControl.App.Abstractions;
using FanControl.App.Persistence;
using FanControl.App.UseCases;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace FanControl.Service;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class Program
{
    public static async Task Main(string[] args)
    {
        using var singleInstance = new Mutex(true, @"Local\FanControlDaemon", out var createdNew);

        if (!createdNew)
        {
            return;
        }

        var builder = Host.CreateApplicationBuilder(args);

        if (OperatingSystem.IsWindows())
        {
            builder.Services.AddWindowsService(options =>
            {
                options.ServiceName = "FanControlService";
            });

            // Replaces the lifetime AddWindowsService registered, to hear about sleep and wake.
            if (WindowsServiceHelpers.IsWindowsService())
                builder.Services.AddSingleton<IHostLifetime, PowerAwareServiceLifetime>();
        }

        builder.Services.AddHardwareBackends(builder.Configuration);
        // A simulated machine keeps its own state, so trying it never touches the curves of the real one.
        var stateFileName = HardwareBackends.IsSimulated(builder.Configuration)
            ? "fan-control-state.simulation.json"
            : FanControlAppPersister.StateFileName;
        var statePath = builder.Configuration["FanControl:StatePath"] ?? FanControlAppPersister.AppDataPath(stateFileName);
        builder.Services.AddSingleton<IFanControlPersister>(new FanControlAppPersister(statePath));
        builder.Services.AddSingleton<AttachFanControllerUseCase>();
        builder.Services.AddSingleton<SaveFanCurveUseCase>();
        builder.Services.AddSingleton<IFanControlApp, FanControlApp>();
        builder.Services.AddSingleton<ClientActivity>();
        builder.Services.AddSingleton<PowerEvents>();

        builder.Services.AddHostedService<BackgroundDeamon>();
        builder.Services.AddHostedService<BackgroundGateway>();

        var host = builder.Build();

        await host.RunAsync().ConfigureAwait(false);
    }
}
