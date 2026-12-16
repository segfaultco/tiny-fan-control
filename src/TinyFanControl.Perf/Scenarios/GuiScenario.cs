using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TinyFanControl.Perf.Scenarios;

/// <summary>
/// Launches the WinUI app, waits for its window, lets it settle, then samples its CPU time and memory while it
/// sits idle. The app is ended afterwards, so Strobe sees one process tree that exits.
/// </summary>
/// <remarks>
/// <c>--minimize</c> measures a minimized window. It lets the window settle first: WinUI crashes (0xC000027B) when a
/// window that draws its own title bar is minimized before its first layout.
/// </remarks>
internal sealed partial class GuiScenario : IScenario
{
    private const int SwMinimize = 6;

    public string Name => "gui";

    public string Usage => "--exe <TinyFanControl.WinUI3.exe> [--seconds 20] [--settle-ms 3000] [--minimize] [--kill-existing] [-- <app args, e.g. --demo>]";

    public string Description => "Idle CPU (ms/s) and memory of the app window. Use -- --demo to run without the service.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var exe = Path.GetFullPath(options.RequiredString("exe"));
        var seconds = options.Int("seconds", 20);
        var settleMs = options.Int("settle-ms", 3000, min: 0);

        if (!File.Exists(exe)) throw new UsageException($"No such file: {exe}");

        // The app is single-instance: a second launch hands over to the running one and exits, which would
        // measure the wrong process. Never end the user's instance unless asked.
        var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
        if (running.Length > 0)
        {
            if (!options.Flag("kill-existing"))
            {
                Console.Error.WriteLine("The app is already running. Close it, or pass --kill-existing.");
                return 1;
            }

            foreach (var process in running)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
        }

        var launch = Stopwatch.StartNew();
        var startInfo = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var arg in options.PassThrough) startInfo.ArgumentList.Add(arg);
        using var app = Process.Start(startInfo) ?? throw new InvalidOperationException("The app did not start.");

        try
        {
            while (app.MainWindowHandle == 0 && !app.HasExited && launch.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(5);
                app.Refresh();
            }

            if (ReportExit(app, report) || app.MainWindowHandle == 0)
            {
                Console.Error.WriteLine("The app showed no window within 30 s.");
                return 1;
            }

            // When the window handle exists, not when it has painted: a coarse launch signal, noisy run to run.
            report.Add("time_to_window_ms", launch.Elapsed.TotalMilliseconds, "F0");

            await Task.Delay(settleMs);
            if (ReportExit(app, report)) return 1;

            if (options.Flag("minimize"))
            {
                ShowWindow(app.MainWindowHandle, SwMinimize);
                await Task.Delay(settleMs);
                if (ReportExit(app, report)) return 1;
            }

            app.Refresh();
            var cpuStart = app.TotalProcessorTime;
            var start = Stopwatch.GetTimestamp();
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            if (ReportExit(app, report)) return 1;

            app.Refresh();
            var cpu = app.TotalProcessorTime - cpuStart;
            report.Add("idle_cpu_ms_per_s", cpu.TotalMilliseconds / Stopwatch.GetElapsedTime(start).TotalSeconds);
            report.Add("private_mb", app.PrivateMemorySize64 / 1048576.0, "F1");
            report.Add("threads", app.Threads.Count);
            report.Add("handles", app.HandleCount);
            return 0;
        }
        finally
        {
            if (!app.HasExited)
            {
                app.Kill(entireProcessTree: true);
                app.WaitForExit();
            }
        }
    }

    private static bool ReportExit(Process app, Report report)
    {
        if (!app.HasExited) return false;
        report.Add("app_exited", $"0x{app.ExitCode:X8}");
        return true;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);
}
