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
    public static Task<(int ExitCode, string Output)> TryRunAsync(params string[] args) => Programs.TryRunAsync("winapp", args);
}

internal sealed class WinappException(string[] args, int exitCode, string output)
    : Exception($"winapp {string.Join(' ', args)} failed with {exitCode}:{Environment.NewLine}{output}");
