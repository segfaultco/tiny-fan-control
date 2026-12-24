using System.Diagnostics;
using System.Text;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>Runs command line programs, and gets what they print.</summary>
internal static class Programs
{
    /// <summary>Runs a program and returns its exit code and what it printed, whether it failed or not.</summary>
    public static async Task<(int ExitCode, string Output)> TryRunAsync(string program, params string[] args)
    {
        using var process = Start(program, args);
        // Both at once: a full pipe that nobody reads stops the program.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        return (process.ExitCode, await output + await error);
    }

    /// <summary>Starts a program, whose output the caller has to read.</summary>
    public static Process Start(string program, params string[] args)
    {
        var start = new ProcessStartInfo(program)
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

        return Process.Start(start) ?? throw new InvalidOperationException($"{program} didn't start.");
    }
}
