using FanControl.App.Abstractions;
using Spectre.Console;
using System.CommandLine;

namespace FanControl.CLI.Commands;

public sealed class AttachFanControllerCommand : Command
{
    private Option<string> FanIdOption { get; } = new("--fan-id")
    {
        Description = "Fan identifier",
        Required = true
    };

    private Option<string> ControllerIdOption { get; } = new("--controller-id")
    {
        Description = "Fan controller identifier",
        Required = true
    };

    public AttachFanControllerCommand(IFanControlApp app)
            : base("attach-controller", "Bind a fan to a fan controller")
    {
        Options.Add(FanIdOption);
        Options.Add(ControllerIdOption);

        SetAction(async result =>
        {
            var fanId = result.GetValue(FanIdOption)
                            ?? throw new InvalidOperationException("--fan-id is required.");
            var controllerId = result.GetValue(ControllerIdOption)
                            ?? throw new InvalidOperationException("--controller-id is required.");

            await app.AttachFanControllerAsync(fanId, controllerId).ConfigureAwait(false);

            var fan = app.Fans.FirstOrDefault(candidate =>
                            string.Equals(candidate.Id, fanId, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException($"Fan '{fanId}' was not found after attachment.");

            var attachedController = fan.FanController
                            ?? throw new InvalidOperationException("Fan controller binding did not complete.");

            AnsiConsole.MarkupLine(
                            "[green]Attached[/] fan [blue]{0}[/] ([grey]{1}[/]) to controller [blue]{2}[/] ([grey]{3}[/]).",
                            fan.Name,
                            fan.Id,
                            attachedController.Name,
                            attachedController.Id);
        });
    }
}
