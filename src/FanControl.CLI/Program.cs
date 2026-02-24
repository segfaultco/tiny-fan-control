using FanControl.App;
using FanControl.App.Abstractions;
using FanControl.App.Persistence;
using FanControl.Core.Abstractions;
using FanControl.Core.Hardware.Providers;
using FanControl.Core.Services;
using FanControl.CLI.Commands;
using FanControl.App.UseCases;
using Microsoft.Extensions.DependencyInjection;
using System.CommandLine;
using System.Diagnostics;

namespace FanControl.CLI;

class Program
{
    static async Task<int> Main(string[] args)
    {
        var process = Process.GetCurrentProcess();
        process.PriorityClass = ProcessPriorityClass.BelowNormal;

        var services = new ServiceCollection();

        services.AddSingleton<IHardwareProvider, LibreHardwareMonitorProvider>();
        services.AddSingleton<IHardwareProviderFacade, HardwareProviderFacade>();
        services.AddSingleton<IFanControlPersister, FanControlAppPersister>();
        services.AddSingleton<EnumerateHardwareUseCase>();
        services.AddSingleton<ConfigureHardwareUseCase>();
        services.AddSingleton<AttachFanControllerUseCase>();
        services.AddSingleton<AttachFanCurveUseCase>();
        services.AddSingleton<IFanControlApp, FanControlApp>();

        var serviceProvider = services.BuildServiceProvider();
        var app = serviceProvider.GetRequiredService<IFanControlApp>();

        var rootCommand = new RootCommand("Windows Fan Control CLI")
                                {
                                                        new ListCommand(app),
                                                        new AttachFanControllerCommand(app),
                                                        new AttachFanCurveCommand(app),
                                                        new DaemonCommand(app)
                                };

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            await app.InitAsync(cts.Token);

            var exitCode = await rootCommand.Parse(args).InvokeAsync(cancellationToken: cts.Token);

            return exitCode;
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
