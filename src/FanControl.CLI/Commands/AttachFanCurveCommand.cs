using FanControl.App.Abstractions;
using FanControl.Core.Models;
using Spectre.Console;
using System.CommandLine;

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

    private Option<string> PointsOption { get; } = new("--points")
    {
        Description = "Curve points as temp:percent pairs separated by commas, e.g. 30:25,50:70",
        Required = true
    };

    private Option<float> HysteresisOption { get; } = new("--hysteresis-c")
    {
        Description = "Optional temperature hysteresis in °C",
        DefaultValueFactory = _ => 0f
    };

    private Option<int> ProbeIntervalOption { get; } = new("--probe-interval-ms")
    {
        Description = "Sensor probe interval in milliseconds",
        DefaultValueFactory = _ => FanCurve.DefaultProbeIntervalMs
    };

    public AttachFanCurveCommand(IFanControlApp app)
            : base("attach-curve", "Create a fan curve that drives one or more fans")
    {
        Options.Add(FanIdOption);
        Options.Add(NameOption);
        Options.Add(SensorIdOption);
        Options.Add(PointsOption);
        Options.Add(HysteresisOption);
        Options.Add(ProbeIntervalOption);

        SetAction(async result =>
        {
            var fanIds = result.GetValue(FanIdOption) is { Length: > 0 } ids
                                        ? ids
                                        : throw new InvalidOperationException("--fan-id is required.");
            var name = result.GetValue(NameOption);
            var sensorId = result.GetValue(SensorIdOption)
                                        ?? throw new InvalidOperationException("--sensor-id is required.");
            var pointsRaw = result.GetValue(PointsOption)
                                        ?? throw new InvalidOperationException("--points is required.");
            var hysteresis = result.GetValue(HysteresisOption);
            var probeIntervalMs = result.GetValue(ProbeIntervalOption);

            if (probeIntervalMs <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(probeIntervalMs), "--probe-interval-ms must be greater than 0.");
            }

            var points = ParsePoints(pointsRaw);

            if (string.IsNullOrWhiteSpace(name))
            {
                var firstFan = app.Fans.FirstOrDefault(fan => string.Equals(fan.Id, fanIds[0], StringComparison.OrdinalIgnoreCase));
                name = firstFan is null ? fanIds[0] : FanCurve.DefaultNameFor(firstFan);
            }

            var fanCurve = await app.SaveFanCurveAsync(new FanCurveDefinition(
                                 null,
                                 name,
                                 sensorId,
                                 fanIds,
                                 points,
                                 hysteresis,
                                 probeIntervalMs)).ConfigureAwait(false);

            AnsiConsole.MarkupLine(
                                 "[green]Created[/] curve [blue]{0}[/] ({1}) for fans [blue]{2}[/] using sensor [blue]{3}[/] with probe interval [blue]{4} ms[/].",
                                 Markup.Escape(fanCurve.Name),
                                 fanCurve.Id.ToString("N"),
                                 Markup.Escape(string.Join(", ", fanCurve.Fans.Select(fan => fan.Id))),
                                 fanCurve.Sensor.Id,
                                 fanCurve.ProbeIntervalMs);
        });
    }

    private static IReadOnlyCollection<(float TemperatureC, int Percentage)> ParsePoints(string pointsRaw)
    {
        var tokens = pointsRaw
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (tokens.Length == 0)
        {
            throw new ArgumentException("--points must contain at least one temp:percent pair.", nameof(pointsRaw));
        }

        var points = new List<(float TemperatureC, int Percentage)>(tokens.Length);

        foreach (var token in tokens)
        {
            var pair = token.Split(':', StringSplitOptions.TrimEntries);
            if (pair.Length != 2)
            {
                throw new ArgumentException($"Invalid point '{token}'. Use temp:percent format.", nameof(pointsRaw));
            }

            if (!float.TryParse(pair[0], out var temperatureC))
            {
                throw new ArgumentException($"Invalid temperature '{pair[0]}' in point '{token}'.", nameof(pointsRaw));
            }

            if (!int.TryParse(pair[1], out var percentage))
            {
                throw new ArgumentException($"Invalid percentage '{pair[1]}' in point '{token}'.", nameof(pointsRaw));
            }

            points.Add((temperatureC, percentage));
        }

        return points;
    }
}
