using System.Diagnostics;
using System.Text;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>Runs command line programs, and gets what they print.</summary>
internal static class Programs
{
    /// <summary>Runs a program and returns what it printed.</summary>
    /// <exception cref="ProgramException">Thrown when it fails.</exception>
    public static async Task<string> RunAsync(string program, params string[] args)
    {
        var (exitCode, output) = await TryRunAsync(program, args);
        return exitCode == 0 ? output : throw new ProgramException(program, args, exitCode, output);
    }

    /// <summary>Runs a program and returns its exit code and what it printed, whether it failed or not.</summary>
    public static async Task<(int ExitCode, string Output)> TryRunAsync(string program, params string[] args)
    {
        var printed = await Process.RunAndCaptureTextAsync(StartInfo(program, args));
        return (printed.ExitStatus.ExitCode, printed.StandardOutput + printed.StandardError);
    }

    /// <summary>Starts a program, whose output the caller has to read.</summary>
    public static Process Start(string program, params string[] args) =>
        Process.Start(StartInfo(program, args)) ?? throw new InvalidOperationException($"{program} didn't start.");

    private static ProcessStartInfo StartInfo(string program, string[] args) => new(program, args)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
        UseShellExecute = false,
        Environment = { ["NO_COLOR"] = "1" },
    };
}

internal sealed class ProgramException(string program, string[] args, int exitCode, string output)
    : Exception($"{program} {string.Join(' ', args)} failed with {exitCode}:{Environment.NewLine}{output}");
