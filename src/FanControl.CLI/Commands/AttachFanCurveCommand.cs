using System.CommandLine;
using System.CommandLine.Parsing;
using FanControl.Ipc;
using Spectre.Console;

namespace FanControl.CLI.Commands;

public sealed class AttachFanCurveCommand : Command
{
    private Option<string[]> FanIdOption { get; } = new("--fan-id")
    {
        Description = "Fan identifier. Repeat to drive several fans with the same curve.",
        Required = true,
        AllowMultipleArgumentsPerToken = true
    };

    private Option<string?> NameOption { get; } = new("--name")
    {
        Description = "Curve name. Defaults to the first fan's name."
    };

    private Option<string> SensorIdOption { get; } = new("--sensor-id")
    {
        Description = "Temperature sensor identifier",
        Required = true
    };

    private Option<CurvePointDto[]> PointsOption { get; } = new("--points")
    {
        Description = "Curve points as temp:percent pairs separated by commas, e.g. 30:25,50:70",
        Required = true,
        CustomParser = ParsePoints
    };

    private Option<float> HysteresisOption { get; } = new("--hysteresis-c")
    {
        Description = "Optional temperature hysteresis in °C",
        DefaultValueFactory = _ => 0f
    };

    private Option<int> ProbeIntervalOption { get; } = new("--probe-interval-ms")
    {
        Description = "Sensor probe interval in milliseconds",
        DefaultValueFactory = _ => SaveFanCurveMessage.DefaultProbeIntervalMs
    };

    public AttachFanCurveCommand(IDaemonClient client, IAnsiConsole console)
        : base("attach-curve", "Create a fan curve that drives one or more fans")
    {
        Options.Add(FanIdOption);
        Options.Add(NameOption);
        Options.Add(SensorIdOption);
        Options.Add(PointsOption);
        Options.Add(HysteresisOption);
        Options.Add(ProbeIntervalOption);

        SetAction(async (result, cancellationToken) =>
        {
            var fanIds = result.GetRequiredValue(FanIdOption);
            var name = result.GetValue(NameOption);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = NameAfter(fanIds[0], await client.GetSnapshotAsync(cancellationToken).ConfigureAwait(false));
            }

            var curve = new SaveFanCurveMessage(
                Guid.NewGuid().ToString(),
                name,
                result.GetRequiredValue(SensorIdOption),
                fanIds,
                result.GetRequiredValue(PointsOption),
                result.GetValue(HysteresisOption),
                result.GetValue(ProbeIntervalOption));

            await client.SaveCurveAsync(curve, cancellationToken).ConfigureAwait(false);

            console.MarkupLineInterpolated(
                $"[green]Created[/] curve [blue]{name}[/] ({curve.CurveId}) for fans [blue]{string.Join(", ", fanIds)}[/] using sensor [blue]{curve.SensorId}[/] with probe interval [blue]{curve.ProbeIntervalMs} ms[/].");
        });
    }

    /// <summary>The name a curve gets after its fan, or after the fan's id when the fan has none or isn't there.</summary>
    private static string NameAfter(string fanId, CurrentSnapshotMessage snapshot)
    {
        var fanName = snapshot.FindFan(fanId)?.Name;
        var name = string.IsNullOrWhiteSpace(fanName) ? fanId : fanName.Trim();

        return name.Length <= SaveFanCurveMessage.MaxNameLength ? name : name[..SaveFanCurveMessage.MaxNameLength];
    }

    private static CurvePointDto[]? ParsePoints(ArgumentResult result)
    {
        var points = new List<CurvePointDto>();

        foreach (var point in result.Tokens.SelectMany(token => token.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            var pair = point.Split(':', StringSplitOptions.TrimEntries);
            if (pair.Length != 2)
            {
                result.AddError($"Invalid point '{point}'. Use temp:percent format.");
                return null;
            }

            if (!float.TryParse(pair[0], out var temperatureC))
            {
                result.AddError($"Invalid temperature '{pair[0]}' in point '{point}'.");
                return null;
            }

            if (!int.TryParse(pair[1], out var percentage))
            {
                result.AddError($"Invalid percentage '{pair[1]}' in point '{point}'.");
                return null;
            }

            points.Add(new CurvePointDto(temperatureC, percentage));
        }

        return points.ToArray();
    }
}
