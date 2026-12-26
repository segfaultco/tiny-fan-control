using System.CommandLine;
using System.CommandLine.Invocation;
using System.Globalization;
using Spectre.Console;
using TinyFanControl.CLI.Commands;
using TinyFanControl.Ipc;

namespace TinyFanControl.CLI;

/// <summary>The command line: one command, and what it asks of the service.</summary>
public static class TinyFanControlCli
{
    internal const int FailureExitCode = 1;
    private const int InterruptedExitCode = 130;

    /// <summary>How often <c>discover</c> asks how a search or a test goes; tests make it short.</summary>
    internal static TimeSpan DiscoveryPollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Runs the command in <paramref name="args"/>. One that fails says why on <paramref name="error"/>.</summary>
    /// <returns>The exit code.</returns>
    public static async Task<int> RunAsync(
        string[] args,
        IDaemonClient client,
        IAnsiConsole console,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        // A command means the same on every machine: 1.5 is one and a half, also where Windows writes 1,5.
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        var command = new RootCommand("TinyFanControl CLI")
        {
            new ListCommand(client, console),
            new AttachFanCurveCommand(client, console),
            new SetFanModeCommand(client, console),
            new SetThermalProfileCommand(client, console),
            new DiagnosticsCommand(client, console),
            new DiscoverCommand(client, console, error, DiscoveryPollInterval),
        }.Parse(args);

        // The help is for choosing a command; what is wrong with one is a sentence.
        if (command is { CommandResult.Command: not RootCommand, Action: ParseErrorAction parseError })
        {
            parseError.ShowHelp = false;
        }

        try
        {
            return await command.InvokeAsync(
                new InvocationConfiguration
                {
                    EnableDefaultExceptionHandler = false,
                    Error = error,
                    // Time for an interrupted discover to stop its test, which hands the fan back first.
                    ProcessTerminationTimeout = TimeSpan.FromSeconds(10),
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return InterruptedExitCode;
        }
        catch (Exception exception) when (exception is DaemonException or IOException or UnauthorizedAccessException)
        {
            // The last two are about a file, as a rule the one to save, and their message names it.
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return FailureExitCode;
        }
    }
}
