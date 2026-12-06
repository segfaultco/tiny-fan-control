using FanControl.App;
using FanControl.App.Abstractions;
using FanControl.App.Hardware;
using FanControl.App.Persistence;
using FanControl.Core.Hardware;
using FanControl.Hardware.Lhm;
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

        services.AddSingleton<IHardwareBackend, LhmBackend>();
        services.AddSingleton<HardwareRuntime>();
        services.AddSingleton<IFanControlPersister, FanControlAppPersister>();
        services.AddSingleton<AttachFanControllerUseCase>();
        services.AddSingleton<SaveFanCurveUseCase>();
        services.AddSingleton<IFanControlApp, FanControlApp>();

        var serviceProvider = services.BuildServiceProvider();
        var app = serviceProvider.GetRequiredService<IFanControlApp>();

        var rootCommand = new RootCommand("Windows Fan Control CLI")
                                {
                                                        new ListCommand(app),
                                                        new AttachFanControllerCommand(app),
                                                        new AttachFanCurveCommand(app),
                                                        new SetFanModeCommand(app),
                                                        new SetThermalProfileCommand(app),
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
