using System.CommandLine;
using Spectre.Console;
using TinyFanControl.Diagnostics;
using TinyFanControl.Ipc;

namespace TinyFanControl.CLI.Commands;

/// <summary>
/// Looks for this machine's fan control, tests it, and opts into it, through the service, which runs the search and the
/// test in the background: this command follows them until they end. Ctrl+C stops them. A control no built-in profile
/// validates comes from the firmware's code: its test first reads the fan under load, and accepting it saves it as this
/// device's fan profile.
/// </summary>
public sealed class DiscoverCommand : Command
{
    private Option<int?> TestOption { get; } = new("--test")
    {
        Description = "Test a control: its fan runs at full speed, then at each level, for up to twelve minutes. One found in the firmware is first read under load, for a few minutes",
    };

    private Option<int?> AcceptOption { get; } = new("--accept")
    {
        Description = "Use a control whose test passed: TinyFanControl may then drive the fan. One found in the firmware is saved as this device's fan profile",
    };

    private Option<bool> CancelOption { get; } = new("--cancel")
    {
        Description = "Stop a search or a test",
    };

    private Option<bool> YesOption { get; } = new("--yes")
    {
        Description = "Test without asking first",
    };

    private Option<bool> ExportOption { get; } = new("--export")
    {
        Description = "Save the fan profile accepted for this device to a file, to share it so that it can ship for this model",
    };

    private Option<string> OutputOption { get; } = new("--output")
    {
        Description = "The file --export writes",
        DefaultValueFactory = _ => DeviceProfileFile.NewPath(),
    };

    private readonly IDaemonClient client;
    private readonly IAnsiConsole console;
    private readonly TextWriter error;
    private readonly TimeSpan pollInterval;

    /// <param name="client">The service.</param>
    /// <param name="console">Where it shows what happens.</param>
    /// <param name="error">Where it tells why it failed.</param>
    /// <param name="pollInterval">How often it asks the service how a search or a test goes.</param>
    public DiscoverCommand(IDaemonClient client, IAnsiConsole console, TextWriter error, TimeSpan pollInterval)
        : base("discover", "Look for this machine's fan control. It reads the firmware's tables and writes nothing; only a test reaches the embedded controller")
    {
        this.client = client;
        this.console = console;
        this.error = error;
        this.pollInterval = pollInterval;

        Options.Add(TestOption);
        Options.Add(AcceptOption);
        Options.Add(CancelOption);
        Options.Add(YesOption);
        Options.Add(ExportOption);
        Options.Add(OutputOption);
        Validators.Add(result =>
        {
            var export = result.GetValue(ExportOption);
            var chosen = (result.GetValue(TestOption) is null ? 0 : 1) + (result.GetValue(AcceptOption) is null ? 0 : 1)
                + (result.GetValue(CancelOption) ? 1 : 0) + (export ? 1 : 0);
            if (chosen > 1)
                result.AddError("Use only one of --test, --accept, --cancel and --export.");
            if (!export && result.GetResult(OutputOption) is { Implicit: false })
                result.AddError("--output is where --export writes: add --export.");
        });

        SetAction(async (result, cancellationToken) =>
        {
            if (result.GetValue(ExportOption))
                return await ExportAsync(result.GetRequiredValue(OutputOption)).ConfigureAwait(false);
            if (result.GetValue(CancelOption))
                return await CancelAsync(cancellationToken).ConfigureAwait(false);
            if (result.GetValue(AcceptOption) is { } accept)
                return await AcceptAsync(accept, cancellationToken).ConfigureAwait(false);
            if (result.GetValue(TestOption) is { } test)
                return await TestAsync(test, result.GetValue(YesOption), cancellationToken).ConfigureAwait(false);

            return await SearchAsync(cancellationToken).ConfigureAwait(false);
        });
    }

    private async Task<int> SearchAsync(CancellationToken cancellationToken)
    {
        var snapshot = await client.StartDiscoveryAsync(cancellationToken).ConfigureAwait(false);
        console.MarkupLine("Looking for this machine's fan control. It reads the firmware's tables and writes nothing; Ctrl+C stops it.");

        var discovery = await FollowAsync(snapshot.Discovery, DiscoveryStateDto.Discovering, cancellationToken).ConfigureAwait(false);
        switch (discovery?.State)
        {
            case DiscoveryStateDto.Ready:
                ShowCandidates(discovery);
                return 0;
            case DiscoveryStateDto.Failed:
                return await FailAsync($"The search failed: {discovery.Error}").ConfigureAwait(false);
            default:
                return await FailAsync("The search was stopped before it ended.").ConfigureAwait(false);
        }
    }

    private async Task<int> TestAsync(int candidate, bool confirmed, CancellationToken cancellationToken)
    {
        if (!confirmed && !await ConfirmTestAsync(candidate, cancellationToken).ConfigureAwait(false))
            return TinyFanControlCli.FailureExitCode;

        var snapshot = await client.TestDiscoveryCandidateAsync(candidate, cancellationToken).ConfigureAwait(false);
        console.MarkupLineInterpolated($"Testing candidate {candidate}. Ctrl+C stops the test and requests firmware control.");

        var discovery = await FollowAsync(snapshot.Discovery, DiscoveryStateDto.Testing, cancellationToken).ConfigureAwait(false);
        if (discovery?.Error is { } failure)
            return await FailAsync($"The test failed: {failure}").ConfigureAwait(false);
        if (discovery?.LastTest is not { } test || test.Candidate != candidate)
            return await FailAsync("The test was stopped before it ended.").ConfigureAwait(false);

        var speeds = new Table().AddColumns("Level", "Speed");
        foreach (var level in test.Levels)
            speeds.AddRow(Markup.Escape(level.Label), Dashboard.RpmText(level.Rpm));
        console.Write(speeds);

        console.MarkupLine($"{(test.Passed ? "[green]Passed[/]" : "[red]Failed[/]")}: {Markup.Escape(test.Summary)}");
        if (!test.HandedBack)
            console.MarkupLine("[red]The fan wasn't seen back under its firmware's control.[/] Restart the service to retry.");
        if (test.Passed)
            console.MarkupLineInterpolated($"Save it with: tinyfancontrol discover --accept {candidate}");

        return test.Passed ? 0 : TinyFanControlCli.FailureExitCode;
    }

    /// <summary>
    /// Shows what the candidate's test does, as the service words it, and asks whether to run it. Where nobody can answer,
    /// it refuses before asking the service anything.
    /// </summary>
    private async Task<bool> ConfirmTestAsync(int candidate, CancellationToken cancellationToken)
    {
        if (!console.Profile.Capabilities.Interactive)
        {
            await FailAsync("Testing writes to the embedded controller: your curves pause, and the fan runs at full speed, then at each level. Add --yes to test without being asked.").ConfigureAwait(false);
            return false;
        }

        var snapshot = await client.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot.Discovery?.Candidates.FirstOrDefault(found => found.Index == candidate) is not { } tested)
        {
            await FailAsync($"The last search found no candidate {candidate}: look again with tinyfancontrol discover.").ConfigureAwait(false);
            return false;
        }

        console.MarkupLineInterpolated($"Testing [blue]{tested.Summary}[/] writes to the embedded controller:");
        for (var step = 0; step < tested.TestSteps.Count; step++)
            console.MarkupLineInterpolated($"  {step + 1}. {tested.TestSteps[step]}");
        console.MarkupLineInterpolated($"[grey]{tested.Caution}[/]");
        return await console.ConfirmAsync($"Test candidate {candidate}?", defaultValue: false, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> AcceptAsync(int candidate, CancellationToken cancellationToken)
    {
        var snapshot = await client.AcceptDiscoveryCandidateAsync(candidate, cancellationToken).ConfigureAwait(false);
        var accepted = snapshot.Discovery?.Candidates.FirstOrDefault(found => found.Index == candidate);

        console.MarkupLineInterpolated($"[green]Saved[/] candidate {candidate}{(accepted is null ? string.Empty : ": " + accepted.Summary)}");
        console.MarkupLine("Its fan is in [blue]tinyfancontrol list[/] now.");
        if (DeviceProfileFile.Exists())
            console.MarkupLine("To help others with this model, share this device's fan profile with [blue]tinyfancontrol discover --export[/].");

        return 0;
    }

    /// <summary>Copies the device's fan profile from the service's data folder: the service needn't run.</summary>
    private async Task<int> ExportAsync(string path)
    {
        if (!DeviceProfileFile.Export(path))
            return await FailAsync("This device has no fan profile of its own yet: test a control found in the firmware with --test, then save it with --accept.").ConfigureAwait(false);

        console.MarkupLineInterpolated($"[green]Saved[/] [blue]{path}[/].");
        console.MarkupLine("It holds the model, the firmware version and the fan's registers: look through it before you send it.");
        return 0;
    }

    private async Task<int> CancelAsync(CancellationToken cancellationToken)
    {
        var snapshot = await client.CancelDiscoveryAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot.Discovery?.LastTest is { HandedBack: false } test)
            return await FailAsync(test.Summary).ConfigureAwait(false);
        console.MarkupLineInterpolated($"Stopped. Discovery is {snapshot.Discovery?.State.ToString() ?? "not available here"}.");
        return 0;
    }

    /// <summary>
    /// Asks the service how a search or a test goes until it no longer is <paramref name="running"/>, and shows each step.
    /// Stops it when this command is interrupted.
    /// </summary>
    private async Task<DiscoveryDto?> FollowAsync(DiscoveryDto? discovery, DiscoveryStateDto running, CancellationToken cancellationToken)
    {
        string? shown = null;
        try
        {
            while (discovery?.State == running)
            {
                if (discovery.Progress is { } progress && progress.Text != shown)
                {
                    console.MarkupLineInterpolated($"[grey]{progress.Fraction * 100:F0} %[/] {progress.Phase}: {progress.Text}");
                    shown = progress.Text;
                }

                await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
                discovery = (await client.GetSnapshotAsync(cancellationToken).ConfigureAwait(false)).Discovery;
            }

            return discovery;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Left running, a test would keep every fan from its curve for minutes.
            console.MarkupLine("[yellow]Stopping…[/]");
            await CancelAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private void ShowCandidates(DiscoveryDto discovery)
    {
        if (discovery.Candidates.Count == 0)
        {
            console.MarkupLine("[yellow]No fan control was found that could be tested.[/] To help support this machine, share [blue]tinyfancontrol diagnostics[/].");
        }
        else
        {
            var table = new Table().AddColumns("#", "Kind", "Candidate", "Evidence");
            foreach (var candidate in discovery.Candidates)
            {
                table.AddRow(
                    candidate.Index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Markup.Escape(candidate.TestPassed ? "Test passed" : candidate.Kind),
                    Markup.Escape(candidate.Summary),
                    Markup.Escape(string.Join('\n', candidate.Evidence)));
            }

            console.Write(table);
        }

        foreach (var note in discovery.Notes)
            console.MarkupLineInterpolated($"[grey]Note:[/] {note}");

        if (discovery.Candidates.Count > 0)
            console.MarkupLine("Test a control with [blue]tinyfancontrol discover --test <#>[/], then save it with [blue]--accept <#>[/].");
    }

    private async Task<int> FailAsync(string reason)
    {
        await error.WriteLineAsync(reason).ConfigureAwait(false);
        return TinyFanControlCli.FailureExitCode;
    }
}
