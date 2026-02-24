using FanControl.App.Abstractions;
using FanControl.Core.Models;
using Spectre.Console;
using System.CommandLine;

namespace FanControl.CLI.Commands;

public sealed class AttachFanCurveCommand : Command
{
    private Option<string> FanIdOption { get; } = new("--fan-id")
    {
        Description = "Fan identifier",
        Required = true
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
            : base("attach-curve", "Attach a fan curve to a fan")
    {
        Options.Add(FanIdOption);
        Options.Add(SensorIdOption);
        Options.Add(PointsOption);
        Options.Add(HysteresisOption);
        Options.Add(ProbeIntervalOption);

        SetAction(async result =>
        {
            var fanId = result.GetValue(FanIdOption)
                                        ?? throw new InvalidOperationException("--fan-id is required.");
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

            var fanCurve = await app.AttachFanCurveAsync(
                                 fanId,
                                 sensorId,
                                 points,
                                 hysteresis,
                                 probeIntervalMs).ConfigureAwait(false);

            AnsiConsole.MarkupLine(
                                 "[green]Attached[/] curve [blue]{0}[/] to fan [blue]{1}[/] using sensor [blue]{2}[/] with probe interval [blue]{3} ms[/].",
                                 fanCurve.Id.ToString("N"),
                                 fanCurve.Fan.Id,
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
