using System.Diagnostics;
using System.Text;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>
/// The winapp CLI: it starts Windows Sandbox, runs commands in it, and drives apps there through UI Automation.
/// </summary>
internal static class Winapp
{
    /// <summary>Runs winapp and returns what it printed.</summary>
    /// <exception cref="WinappException">Thrown when winapp fails.</exception>
    public static async Task<string> RunAsync(params string[] args)
    {
        var (exitCode, output) = await TryRunAsync(args);
        return exitCode == 0 ? output : throw new WinappException(args, exitCode, output);
    }

    /// <summary>Runs winapp and returns its exit code and what it printed, whether it failed or not.</summary>
    public static async Task<(int ExitCode, string Output)> TryRunAsync(params string[] args)
    {
        var start = new ProcessStartInfo("winapp")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        start.Environment["NO_COLOR"] = "1";
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("winapp didn't start. Install it with: winget install Microsoft.WinAppCli");
        // Both at once: a full pipe that nobody reads stops winapp.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        return (process.ExitCode, await output + await error);
    }
}

internal sealed class WinappException(string[] args, int exitCode, string output)
    : Exception($"winapp {string.Join(' ', args)} failed with {exitCode}:{Environment.NewLine}{output}");
