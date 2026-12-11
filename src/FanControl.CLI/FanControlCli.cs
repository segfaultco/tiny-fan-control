using System.CommandLine;
using System.CommandLine.Invocation;
using System.Globalization;
using FanControl.CLI.Commands;
using FanControl.Ipc;
using Spectre.Console;

namespace FanControl.CLI;

/// <summary>The command line: one command, and what it asks of the service.</summary>
public static class FanControlCli
{
    private const int FailureExitCode = 1;
    private const int InterruptedExitCode = 130;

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

        var command = new RootCommand("Windows Fan Control CLI")
        {
            new ListCommand(client, console),
            new AttachFanCurveCommand(client, console),
            new SetFanModeCommand(client, console),
            new SetThermalProfileCommand(client, console),
            new DiagnosticsCommand(client, console),
        }.Parse(args);

        // The help is for choosing a command; what is wrong with one is a sentence.
        if (command is { CommandResult.Command: not RootCommand, Action: ParseErrorAction parseError })
        {
            parseError.ShowHelp = false;
        }

        try
        {
            return await command.InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false, Error = error },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return InterruptedExitCode;
        }
        catch (DaemonException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return FailureExitCode;
        }
    }
}
