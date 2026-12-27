using System.CommandLine;
using Spectre.Console;
using TinyFanControl.Diagnostics;
using TinyFanControl.Ipc;

namespace TinyFanControl.CLI.Commands;

public sealed class DiagnosticsCommand : Command
{
    private Option<string> OutputOption { get; } = new("--output")
    {
        Description = "The zip to write",
        DefaultValueFactory = _ => DiagnosticsFile.NewPath(),
        CustomParser = OutputPath.Parse
    };

    private Option<int> RecordOption { get; } = new("--record")
    {
        Description = "Also record temperatures and fans for this many seconds, for a problem that shows over time",
        CustomParser = PositiveNumber.Parse
    };

    private Option<bool> DumpsOption { get; } = new("--dumps")
    {
        Description = "Include the crash dumps. They hold what was in memory, and can be large"
    };

    public DiagnosticsCommand(IDaemonClient client, IAnsiConsole console)
        : base("diagnostics", "Save a zip with what it takes to diagnose a problem")
    {
        Options.Add(OutputOption);
        Options.Add(RecordOption);
        Options.Add(DumpsOption);

        SetAction(async (result, cancellationToken) =>
        {
            var options = new DiagnosticsOptions(TimeSpan.FromSeconds(result.GetValue(RecordOption)), result.GetValue(DumpsOption));
            var saved = await DiagnosticsFile.SaveAsync(result.GetRequiredValue(OutputOption), client, options, cancellationToken).ConfigureAwait(false);

            console.MarkupLineInterpolated($"[green]Saved[/] [blue]{saved.Path}[/].");
            console.MarkupLine("It is text: look through it before you send it.");
            if (saved.DumpCount > 0 && !options.IncludeDumps)
            {
                console.MarkupLineInterpolated($"[yellow]TinyFanControl crashed on this machine:[/] --dumps includes its {saved.DumpCount} crash dumps.");
            }
        });
    }
}
