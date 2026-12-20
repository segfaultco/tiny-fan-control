using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace TinyFanControl.Perf.Scenarios;

/// <summary>
/// The app as people keep it, beside the real service on the simulated showcase machine: in the tray (<c>--tray</c>),
/// with its window open, or with the window opened and closed again (<c>--closed</c>). Once both have settled,
/// measures what each process pays per tick. <c>--cycles N</c> instead opens and closes the window N times, as a
/// person does, and reports how the app's memory grows per cycle.
/// </summary>
/// <remarks>
/// The app gets a temporary folder of its own with a finished setup, so the window shows the curves and the user's
/// setup and settings are never read or changed. The app is ended by force afterwards, so its tray icon lingers until
/// the pointer passes over it.
/// </remarks>
internal sealed partial class AppScenario : IScenario
{
    private const string AppProcessName = "TinyFanControl.WinUI3";

    /// <summary>Moves the app's own files: see the app's AppDataFolder.</summary>
    private const string AppDataVariable = "TINYFANCONTROL_APP_DATA";

    private const uint WmClose = 0x0010;

    /// <summary>How often the service ticks with default curves.</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public string Name => "app";

    public string Usage =>
        $"--service <{ServiceScenario.ProcessName}.exe> --exe <{AppProcessName}.exe> [--tray | --closed] [--warmup-s 60] [--seconds 60] | [--cycles 20] [--settle-ms 3000]";

    public string Description => "CPU per tick and memory of the app and the service beside it: in the tray, window open, or window closed. --cycles: memory per open and close.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var serviceExe = Path.GetFullPath(options.RequiredString("service"));
        var appExe = Path.GetFullPath(options.RequiredString("exe"));
        var tray = options.Flag("tray");
        var closed = options.Flag("closed");
        var cycles = options.Int("cycles", 0, min: 0);
        var settle = TimeSpan.FromMilliseconds(options.Int("settle-ms", 3000, min: 0));
        var warmup = TimeSpan.FromSeconds(options.Int("warmup-s", 60, min: ServiceScenario.MinWarmupSeconds));
        var window = TimeSpan.FromSeconds(options.Int("seconds", 60));

        if (tray && (closed || cycles > 0)) throw new UsageException("--tray never opens the window, so there is nothing to close.");
        if (cycles is 1 or 2) throw new UsageException("--cycles needs at least 3 cycles: growth leaves the first out.");

        ServiceScenario.CheckCanSimulate(serviceExe);
        if (!File.Exists(appExe)) throw new UsageException($"No such file: {appExe}");

        // Both are single-instance: a second app hands over to the first, and the service's pipe name is fixed.
        if (Process.GetProcessesByName(ServiceScenario.ProcessName).Length > 0 || Process.GetProcessesByName(AppProcessName).Length > 0)
        {
            Console.Error.WriteLine("The service or the app is already running. Stop the service and exit the app first.");
            return 1;
        }

        var statePath = AppFactory.TempStatePath();
        var appData = Directory.CreateTempSubdirectory("tfcperf-app-").FullName;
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
                if (!tray) await WaitForWindowAsync(app, visible: true);

                if (cycles > 0)
                {
                    await CycleAsync(appExe, app, cycles, settle, report);
                    return 0;
                }

                if (closed)
                {
                    await Task.Delay(settle);
                    await CloseWindowAsync(app);
                }

                await RunForAsync(warmup, service, app);

                var serviceActivity = new Activity(service);
                var appActivity = new Activity(app);
                var start = Stopwatch.GetTimestamp();
                await RunForAsync(window, service, app);
                var ticks = Stopwatch.GetElapsedTime(start) / Tick;

                // A window that closed, or showed again, would have measured another case.
                app.Refresh();
                var shown = app.MainWindowHandle != 0;
                if (shown != (!tray && !closed)) throw new InvalidOperationException(shown ? "The app's window showed again." : "The app's window closed.");

                report.Add("window", shown ? 1 : 0);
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

    /// <summary>
    /// Closes the open window, then opens and closes it again until it closed <paramref name="cycles"/> times, letting it
    /// settle each time. Prints the app's memory after each close and reports its growth per cycle from the second close
    /// on, so what the first opening builds for good, and when the collector happens to run, don't count.
    /// </summary>
    private static async Task CycleAsync(string exe, Process app, int cycles, TimeSpan settle, Report report)
    {
        var samples = new List<(double PrivateMb, int Handles, int Threads)>();
        for (var cycle = 1; cycle <= cycles; cycle++)
        {
            if (cycle > 1) await OpenWindowAsync(exe, app);
            await Task.Delay(settle);
            await CloseWindowAsync(app);
            await Task.Delay(settle);

            app.Refresh();
            if (app.HasExited) throw new InvalidOperationException($"The app exited (0x{app.ExitCode:X8}).");
            (double PrivateMb, int Handles, int Threads) sample = (app.PrivateMemorySize64 / 1048576.0, app.HandleCount, app.Threads.Count);
            samples.Add(sample);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"cycle {cycle}: {sample.PrivateMb:F1} MB private, {sample.Handles} handles, {sample.Threads} threads"));
        }

        // The first close often lands before a collection that the next one sees, so growth leaves it out.
        var settled = samples.Skip(1).ToArray();
        report.Add("cycles", cycles);
        report.Add("first_private_mb", samples[0].PrivateMb, "F1");
        report.Add("last_private_mb", samples[^1].PrivateMb, "F1");
        report.Add("private_mb_per_cycle", Slope(settled.Select(sample => sample.PrivateMb).ToArray()), "F2");
        report.Add("handles_per_cycle", Slope(settled.Select(sample => (double)sample.Handles).ToArray()), "F2");
        report.Add("threads_per_cycle", Slope(settled.Select(sample => (double)sample.Threads).ToArray()), "F2");
    }

    /// <summary>The least-squares growth per step of <paramref name="values"/>, so one noisy sample barely moves it.</summary>
    private static double Slope(double[] values)
    {
        if (values.Length < 2) return 0;
        var meanX = (values.Length - 1) / 2.0;
        var meanY = values.Average();
        var covariance = values.Select((y, x) => (x - meanX) * (y - meanY)).Sum();
        var variance = values.Select((_, x) => (x - meanX) * (x - meanX)).Sum();
        return covariance / variance;
    }

    /// <summary>Opens the window as a person does: launching the app again, which hands over to the running one.</summary>
    private static async Task OpenWindowAsync(string exe, Process app)
    {
        using (var launch = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false }) ?? throw new InvalidOperationException("The app did not start."))
        {
            await launch.WaitForExitAsync().WaitAsync(Timeout);
        }

        await WaitForWindowAsync(app, visible: true);
    }

    /// <summary>Closes the window as its close button does; the app hides it and keeps running.</summary>
    private static async Task CloseWindowAsync(Process app)
    {
        app.Refresh();
        if (!PostMessage(app.MainWindowHandle, WmClose, 0, 0)) throw new InvalidOperationException("The window could not be closed.");
        await WaitForWindowAsync(app, visible: false);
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

    /// <summary>Waits until the app has a visible window, or none.</summary>
    private static async Task WaitForWindowAsync(Process app, bool visible)
    {
        var start = Stopwatch.GetTimestamp();
        app.Refresh();
        while ((app.MainWindowHandle != 0) != visible)
        {
            if (app.HasExited) throw new InvalidOperationException($"The app exited (0x{app.ExitCode:X8}).");
            if (Stopwatch.GetElapsedTime(start) > Timeout) throw new TimeoutException(visible ? "The app showed no window." : "The app's window did not close.");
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

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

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
