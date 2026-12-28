using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using Spectre.Console;
using TinyFanControl.Ipc;

namespace TinyFanControl.CLI.Commands;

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
        Description = $"Curve points as temp:percent pairs separated by commas, e.g. 30:25,50:70, at most {SaveFanCurveMessage.MaxPoints}",
        Required = true,
        CustomParser = ParsePoints
    };

    private Option<float> HysteresisOption { get; } = new("--hysteresis-c")
    {
        Description = $"Optional temperature hysteresis in °C, at most {SaveFanCurveMessage.MaximumTemperatureHysteresisC}",
        DefaultValueFactory = _ => SaveFanCurveMessage.DefaultTemperatureHysteresisC,
        CustomParser = ParseHysteresis
    };

    private Option<int> ProbeIntervalOption { get; } = new("--probe-interval-ms")
    {
        Description = $"How often the curve reads its sensor, in milliseconds, from {SaveFanCurveMessage.MinimumProbeIntervalMs} to {SaveFanCurveMessage.MaximumProbeIntervalMs}",
        DefaultValueFactory = _ => SaveFanCurveMessage.DefaultProbeIntervalMs,
        CustomParser = ParseProbeInterval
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
            var curve = new SaveFanCurveMessage(
                Guid.NewGuid().ToString(),
                result.GetValue(NameOption) ?? string.Empty,
                result.GetRequiredValue(SensorIdOption),
                fanIds,
                result.GetRequiredValue(PointsOption),
                result.GetValue(HysteresisOption),
                result.GetValue(ProbeIntervalOption));

            var snapshot = await client.SaveCurveAsync(curve, cancellationToken).ConfigureAwait(false);

            console.MarkupLineInterpolated(
                $"[green]Created[/] curve [blue]{snapshot.FindCurve(curve.CurveId)?.Name}[/] ({curve.CurveId}) for fans [blue]{string.Join(", ", fanIds)}[/] using sensor [blue]{curve.SensorId}[/] with probe interval [blue]{curve.ProbeIntervalMs} ms[/].");
        });
    }

    private static float ParseHysteresis(ArgumentResult result)
    {
        // Without a style, a comma is a thousands separator wherever it stands: 1,5 would be 15.
        if (!float.TryParse(result.Tokens[0].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var hysteresisC)
            || hysteresisC is not (>= 0f and <= SaveFanCurveMessage.MaximumTemperatureHysteresisC))
        {
            result.AddError($"--hysteresis-c must be a number from 0 to {SaveFanCurveMessage.MaximumTemperatureHysteresisC}, with a point for decimals, such as 1.5.");
        }

        return hysteresisC;
    }

    private static int ParseProbeInterval(ArgumentResult result)
    {
        if (!int.TryParse(result.Tokens[0].Value, out var milliseconds)
            || milliseconds is < SaveFanCurveMessage.MinimumProbeIntervalMs or > SaveFanCurveMessage.MaximumProbeIntervalMs)
        {
            result.AddError($"--probe-interval-ms must be a whole number from {SaveFanCurveMessage.MinimumProbeIntervalMs} to {SaveFanCurveMessage.MaximumProbeIntervalMs}.");
        }

        return milliseconds;
    }

    private static CurvePointDto[]? ParsePoints(ArgumentResult result)
    {
        var points = new List<CurvePointDto>();

        foreach (var point in result.Tokens.SelectMany(token => token.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            if (point.Split(':', StringSplitOptions.TrimEntries) is not [var temperature, var percent])
            {
                result.AddError($"Invalid point '{point}'. Use temp:percent format.");
                return null;
            }

            if (!float.TryParse(temperature, out var temperatureC))
            {
                result.AddError($"Invalid temperature '{temperature}' in point '{point}'.");
                return null;
            }

            if (!int.TryParse(percent, out var percentage))
            {
                result.AddError($"Invalid percentage '{percent}' in point '{point}'.");
                return null;
            }

            points.Add(new CurvePointDto(temperatureC, percentage));
        }

        if (points.Count > SaveFanCurveMessage.MaxPoints)
            result.AddError($"--points takes at most {SaveFanCurveMessage.MaxPoints} points.");

        return points.ToArray();
    }
}
