using FanControl.App;
using FanControl.App.Abstractions;
using FanControl.App.Persistence;
using FanControl.App.UseCases;
using FanControl.Core.Abstractions;
using FanControl.Core.Hardware.Providers;
using FanControl.Core.Services;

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
        }

        builder.Services.AddSingleton<IHardwareProvider, LibreHardwareMonitorProvider>();
        builder.Services.AddSingleton<IHardwareProviderFacade, HardwareProviderFacade>();
        builder.Services.AddSingleton<IFanControlPersister, FanControlAppPersister>();
        builder.Services.AddSingleton<EnumerateHardwareUseCase>();
        builder.Services.AddSingleton<ConfigureHardwareUseCase>();
        builder.Services.AddSingleton<AttachFanControllerUseCase>();
        builder.Services.AddSingleton<AttachFanCurveUseCase>();
        builder.Services.AddSingleton<IFanControlApp, FanControlApp>();
        builder.Services.AddSingleton<ClientActivity>();

        builder.Services.AddHostedService<BackgroundDeamon>();
        builder.Services.AddHostedService<BackgroundGateway>();

        var host = builder.Build();

        await host.RunAsync().ConfigureAwait(false);
    }
}
