using System.Diagnostics;

namespace FanControl.Perf.Scenarios;

/// <summary>
/// The app as people keep it, beside the real service on the simulated showcase machine: in the tray (<c>--tray</c>),
/// or with its window open. Once both have settled, measures what each process pays per tick.
/// </summary>
/// <remarks>
/// The app gets a temporary folder of its own with a finished setup, so the window shows the curves and the user's
/// setup and settings are never read or changed. The app is ended by force afterwards, so its tray icon lingers until
/// the pointer passes over it.
/// </remarks>
internal sealed class AppScenario : IScenario
{
    private const string AppProcessName = "FanControl.WinUI3";

    /// <summary>Moves the app's own files: see the app's AppDataFolder.</summary>
    private const string AppDataVariable = "FANCONTROL_APP_DATA";

    /// <summary>The daemon's fixed tick.</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public string Name => "app";

    public string Usage => $"--service <{ServiceScenario.ProcessName}.exe> --exe <{AppProcessName}.exe> [--tray] [--warmup-s 60] [--seconds 60]";

    public string Description => "CPU per tick and memory of the app and the service beside it, in the tray or with the window open.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var serviceExe = Path.GetFullPath(options.RequiredString("service"));
        var appExe = Path.GetFullPath(options.RequiredString("exe"));
        var tray = options.Flag("tray");
        var warmup = TimeSpan.FromSeconds(options.Int("warmup-s", 60, min: ServiceScenario.MinWarmupSeconds));
        var window = TimeSpan.FromSeconds(options.Int("seconds", 60));

        ServiceScenario.CheckCanSimulate(serviceExe);
        if (!File.Exists(appExe)) throw new UsageException($"No such file: {appExe}");

        // Both are single-instance: a second app hands over to the first, and the service's pipe name is fixed.
        if (Process.GetProcessesByName(ServiceScenario.ProcessName).Length > 0 || Process.GetProcessesByName(AppProcessName).Length > 0)
        {
            Console.Error.WriteLine("The service or the app is already running. Stop the service and exit the app first.");
            return 1;
        }

        var statePath = AppFactory.TempStatePath();
        var appData = Directory.CreateTempSubdirectory("fcperf-app-").FullName;
        try
        {
            var curves = await ServiceScenario.WriteStateAsync(statePath);

            // A finished setup, so the window opens on the curves and not on the setup.
            await File.WriteAllTextAsync(Path.Combine(appData, "machine.json"), """{ "kind": "Tower", "fans": {} }""");

            using var service = ServiceScenario.Start(serviceExe, [], statePath);
            Process? app = null;
            try
            {
                await ServiceScenario.WaitUntilReadyAsync(curves);
                app = StartApp(appExe, appData, tray);
                if (!tray) await WaitForWindowAsync(app);

                await RunForAsync(warmup, service, app);

                var serviceActivity = new Activity(service);
                var appActivity = new Activity(app);
                var start = Stopwatch.GetTimestamp();
                await RunForAsync(window, service, app);
                var ticks = Stopwatch.GetElapsedTime(start) / Tick;

                // A closed window would have measured the tray.
                app.Refresh();
                if (!tray && app.MainWindowHandle == 0) throw new InvalidOperationException("The app's window closed.");

                report.Add("window", tray ? 0 : 1);
                serviceActivity.Report(report, "service", ticks);
                appActivity.Report(report, "app", ticks);
                return 0;
            }
            catch (Exception exception) when (exception is TimeoutException or InvalidOperationException)
            {
                Console.Error.WriteLine($"Could not measure: {exception.Message}");
                return 1;
            }
            finally
            {
                Stop(app);
                Stop(service);
                app?.Dispose();
            }
        }
        finally
        {
            AppFactory.DeleteState(statePath);
            try
            {
                Directory.Delete(appData, recursive: true);
            }
            catch (IOException)
            {
                // A file the app still held: the temp folder is cleaned up eventually anyway.
            }
        }
    }

    private static Process StartApp(string exe, string appData, bool tray)
    {
        var startInfo = new ProcessStartInfo(exe) { UseShellExecute = false };
        if (tray) startInfo.ArgumentList.Add("--tray");
        startInfo.Environment[AppDataVariable] = appData;

        // As the service runs here: what a tick costs, not the background recompiling of the methods it calls.
        startInfo.Environment["DOTNET_TieredCompilation"] = "0";
        return Process.Start(startInfo) ?? throw new InvalidOperationException("The app did not start.");
    }

    private static async Task WaitForWindowAsync(Process app)
    {
        var start = Stopwatch.GetTimestamp();
        while (app.MainWindowHandle == 0)
        {
            if (app.HasExited) throw new InvalidOperationException($"The app exited (0x{app.ExitCode:X8}).");
            if (Stopwatch.GetElapsedTime(start) > Timeout) throw new TimeoutException("The app showed no window.");
            await Task.Delay(50);
            app.Refresh();
        }
    }

    /// <summary>Waits <paramref name="duration"/>, and throws if either process exits meanwhile.</summary>
    private static async Task RunForAsync(TimeSpan duration, Process service, Process app)
    {
        await Task.WhenAny(Task.Delay(duration), service.WaitForExitAsync(), app.WaitForExitAsync());
        if (service.HasExited) throw new InvalidOperationException($"The service exited (0x{service.ExitCode:X8}).");
        if (app.HasExited) throw new InvalidOperationException($"The app exited (0x{app.ExitCode:X8}).");
    }

    private static void Stop(Process? process)
    {
        if (process is null || process.HasExited) return;
        process.Kill(entireProcessTree: true);
        process.WaitForExit();
    }

    /// <summary>A process's CPU and wakeups from when this was made.</summary>
    private sealed class Activity(Process process)
    {
        private readonly ulong _cycles = ProcessActivity.Cycles(process);
        private readonly Dictionary<long, long> _wakeups = ProcessActivity.Wakeups(process);

        public void Report(Report report, string prefix, double ticks)
        {
            var cycles = ProcessActivity.Cycles(process) - _cycles;
            var wakeups = ProcessActivity.Between(_wakeups, ProcessActivity.Wakeups(process));
            process.Refresh();
            report.Add($"{prefix}.cpu_mcycles_per_tick", cycles / 1e6 / ticks, "F3");
            report.Add($"{prefix}.wakeups_per_tick", wakeups / ticks, "F2");
            report.Add($"{prefix}.private_mb", process.PrivateMemorySize64 / 1048576.0, "F1");
            report.Add($"{prefix}.working_set_mb", process.WorkingSet64 / 1048576.0, "F1");
            report.Add($"{prefix}.threads", process.Threads.Count);
            report.Add($"{prefix}.handles", process.HandleCount);
        }
    }
}
