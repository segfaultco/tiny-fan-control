using System.Diagnostics;
using System.IO.Pipes;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Simulation;
using TinyFanControl.Ipc;

namespace TinyFanControl.Perf.Scenarios;

/// <summary>
/// Launches the real service on the simulated showcase machine with one curve per kind of fan, lets it warm up, then
/// samples its CPU and memory while it ticks, optionally with a client polling it like the app does. The service is
/// killed afterwards: its fans are simulated and its state file is temporary.
/// </summary>
internal sealed class ServiceScenario : IScenario
{
    internal const string ProcessName = "TinyFanControl.Service";
    private const string PipeName = "tinyfancontrol-service";

    /// <summary>Waiting for the service to be ready counts as watching it, which its ClientActivity remembers for 10 s.</summary>
    internal const int MinWarmupSeconds = 15;

    /// <summary>How often the service ticks with default curves. With --probe-ms, "per tick" still means per 2 s.</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public string Name => "service";

    public string Usage => $"--exe <{ProcessName}.exe> [--warmup-s 60] [--seconds 60] [--watched] [--poll-ms 2000] [--probe-ms 2000[,...]] [-- <service args, as --key=value>]";

    public string Description => "CPU per tick and memory of the service on simulated hardware. --watched polls it like the app.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var exe = Path.GetFullPath(options.RequiredString("exe"));
        var warmup = TimeSpan.FromSeconds(options.Int("warmup-s", 60, min: MinWarmupSeconds));
        var window = TimeSpan.FromSeconds(options.Int("seconds", 60));
        var pollMs = options.Int("poll-ms", 2000);
        TimeSpan? pollInterval = options.Flag("watched") ? TimeSpan.FromMilliseconds(pollMs) : null;
        var probeIntervals = options.Ints("probe-ms", FanCurve.DefaultProbeIntervalMs, min: FanCurve.MinimumProbeIntervalMs);

        CheckCanSimulate(exe);

        // A bare --key would take the argument after it as its value, i.e. our switch to the simulated machine.
        if (options.PassThrough.FirstOrDefault(arg => !arg.Contains('=')) is { } bare)
            throw new UsageException($"Service arguments need the form --key=value, not '{bare}'.");

        // The service is single-instance and its pipe name is fixed, so this would measure or ask the wrong process.
        if (Process.GetProcessesByName(ProcessName).Length > 0)
        {
            Console.Error.WriteLine("The service is already running. Stop it first.");
            return 1;
        }

        var statePath = AppFactory.TempStatePath();
        try
        {
            var curves = await WriteStateAsync(statePath, probeIntervals);
            using var service = Start(exe, options.PassThrough, statePath);
            try
            {
                await WaitUntilReadyAsync(curves);
                await RunForAsync(service, warmup, pollInterval);
                await MeasureAsync(service, window, pollInterval, report);
                return 0;
            }
            catch (Exception exception)
            {
                // A service that dies fails a request first, so give it a moment to be gone.
                if (service.WaitForExit(1000))
                    report.Add("service_exited", $"0x{service.ExitCode:X8}");
                else
                    Console.Error.WriteLine($"The service could not be measured: {exception.Message}");
                return 1;
            }
            finally
            {
                if (!service.HasExited)
                {
                    service.Kill();
                    service.WaitForExit();
                }
            }
        }
        finally
        {
            AppFactory.DeleteState(statePath);
        }
    }

    /// <summary>Throws unless <paramref name="exe"/> is a service that can run on the simulated machine.</summary>
    internal static void CheckCanSimulate(string exe)
    {
        if (!File.Exists(exe)) throw new UsageException($"No such file: {exe}");

        // A service from before the rename ignores the switch to the simulated machine, and would drive the real fans.
        var product = FileVersionInfo.GetVersionInfo(exe).ProductName;
        if (product != "TinyFanControl")
            throw new UsageException($"{exe} can't simulate hardware: its product is '{product}', not TinyFanControl.");
    }

    /// <summary>Saves the showcase machine with one curve per fan it can drive, and gets how many curves that is.</summary>
    internal static async Task<int> WriteStateAsync(string statePath, params int[] probeIntervals)
    {
        using var app = await AppFactory.CreateWithCurvesAsync(statePath, SimulatedBackend.CreateShowcase(), probeIntervals);
        return app.FanCurves.Count;
    }

    internal static Process Start(string exe, string[] args, string statePath)
    {
        // The service logs to its stdout; ours is for results.
        using var discard = File.OpenNullHandle();
        var startInfo = new ProcessStartInfo(exe) { UseShellExecute = false, StandardOutputHandle = discard };
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);

        // Last, because the last value of a key wins: never the real hardware, never the user's state.
        startInfo.ArgumentList.Add($"--TinyFanControl:Backends:{SimulatedBackend.BackendId}:Enabled=true");
        startInfo.ArgumentList.Add($"--TinyFanControl:StatePath={statePath}");

        // As tfcperf itself runs: what a tick costs, not the background recompiling of the methods it calls.
        startInfo.Environment["DOTNET_TieredCompilation"] = "0";
        return Process.Start(startInfo) ?? throw new InvalidOperationException("The service did not start.");
    }

    /// <summary>Waits until the service has opened the simulated machine and bound every curve to it.</summary>
    internal static async Task WaitUntilReadyAsync(int curves)
    {
        var start = Stopwatch.GetTimestamp();
        while ((await RequestSnapshotAsync()).FanCurves.Count != curves)
        {
            if (Stopwatch.GetElapsedTime(start) > Timeout) throw new TimeoutException($"It did not load the {curves} curves.");
            await Task.Delay(100);
        }
    }

    private static async Task MeasureAsync(Process service, TimeSpan window, TimeSpan? pollInterval, Report report)
    {
        var cpuStart = service.TotalProcessorTime;
        var cyclesStart = ProcessActivity.Cycles(service);
        var wakeupsStart = ProcessActivity.Wakeups(service);
        var start = Stopwatch.GetTimestamp();

        var requests = await RunForAsync(service, window, pollInterval);

        var ticks = Stopwatch.GetElapsedTime(start) / Tick;
        var cycles = ProcessActivity.Cycles(service) - cyclesStart;
        var wakeups = ProcessActivity.Between(wakeupsStart, ProcessActivity.Wakeups(service));
        var cpu = service.TotalProcessorTime - cpuStart;
        service.Refresh();
        report.Add("requests", requests);
        report.Add("cpu_ms_per_tick", cpu.TotalMilliseconds / ticks, "F3");
        report.Add("cpu_mcycles_per_tick", cycles / 1e6 / ticks, "F3");
        report.Add("wakeups_per_tick", wakeups / ticks, "F2");
        report.Add("private_mb", service.PrivateMemorySize64 / 1048576.0, "F1");
        report.Add("working_set_mb", service.WorkingSet64 / 1048576.0, "F1");
        report.Add("threads", service.Threads.Count);
        report.Add("handles", service.HandleCount);
        report.Add("icu_loaded", service.Modules.Cast<ProcessModule>().Any(IsIcu) ? 1 : 0);
    }

    /// <summary>
    /// Lets the service run for <paramref name="duration"/>, polling it every <paramref name="pollInterval"/> if there
    /// is one. Returns how many requests it answered.
    /// </summary>
    private static async Task<int> RunForAsync(Process service, TimeSpan duration, TimeSpan? pollInterval)
    {
        var requests = 0;
        var end = Task.WhenAny(Task.Delay(duration), service.WaitForExitAsync());
        while (pollInterval is { } interval && !end.IsCompleted)
        {
            await RequestSnapshotAsync();
            requests++;
            await Task.WhenAny(end, Task.Delay(interval));
        }

        await end;
        if (service.HasExited) throw new InvalidOperationException("It exited.");
        return requests;
    }

    /// <summary>Asks for a snapshot over a connection of its own, like the app.</summary>
    /// <remarks>On another thread, because the protocol's reads block theirs, and a service that hangs must time out.</remarks>
    private static Task<CurrentSnapshotMessage> RequestSnapshotAsync() =>
        Task.Run(async () =>
        {
            await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync();
            return (CurrentSnapshotMessage)await new StreamProtocol().RequestAsync(pipe, new RequestSnapshotMessage(), CancellationToken.None);
        }).WaitAsync(Timeout);

    private static bool IsIcu(ProcessModule module) =>
        module.ModuleName.StartsWith("icu", StringComparison.OrdinalIgnoreCase);
}
