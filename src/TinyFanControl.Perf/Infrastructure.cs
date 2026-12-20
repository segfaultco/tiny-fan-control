using System.Globalization;
using TinyFanControl.App;
using TinyFanControl.App.Hardware;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Simulation;
using TinyFanControl.Persistence;

namespace TinyFanControl.Perf;

internal interface IScenario
{
    string Name { get; }

    string Usage { get; }

    string Description { get; }

    Task<int> RunAsync(Options options, Report report);
}

internal sealed class UsageException(string message) : Exception(message);

/// <summary><c>--name value</c> options and bare flags; everything after <c>--</c> is passed through.</summary>
internal sealed class Options
{
    private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);

    public Options(string[] args)
    {
        var separator = Array.IndexOf(args, "--");
        PassThrough = separator < 0 ? [] : args[(separator + 1)..];
        var own = separator < 0 ? args : args[..separator];

        for (var i = 0; i < own.Length; i++)
        {
            if (!own[i].StartsWith("--", StringComparison.Ordinal))
            {
                throw new UsageException($"Unexpected argument '{own[i]}'.");
            }

            var hasValue = i + 1 < own.Length && !own[i + 1].StartsWith("--", StringComparison.Ordinal);
            _values[own[i][2..]] = hasValue ? own[++i] : null;
        }
    }

    public string[] PassThrough { get; }

    public int Int(string name, int defaultValue, int min = 1) =>
        _values.TryGetValue(name, out var raw) ? Parse(name, raw, min) : defaultValue;

    /// <summary>One integer or more, with commas between them.</summary>
    public int[] Ints(string name, int defaultValue, int min = 1) =>
        _values.TryGetValue(name, out var raw) ? [.. (raw ?? "").Split(',').Select(part => Parse(name, part, min))] : [defaultValue];

    private static int Parse(string name, string? raw, int min) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= min
            ? value
            : throw new UsageException($"--{name} needs an integer >= {min}.");

    public string? String(string name) => _values.TryGetValue(name, out var raw) ? raw : null;

    public string RequiredString(string name) =>
        String(name) ?? throw new UsageException($"--{name} is required.");

    public bool Flag(string name) => _values.ContainsKey(name);
}

/// <summary>Writes results as <c>key=value</c> lines with invariant formatting, so runs diff and parse cleanly.</summary>
internal sealed class Report
{
    public void Add(string key, string value) => Console.WriteLine($"{key}={value}");

    public void Add(string key, int value) => Add(key, value.ToString(CultureInfo.InvariantCulture));

    public void Add(string key, double value, string format = "F2") => Add(key, value.ToString(format, CultureInfo.InvariantCulture));
}

/// <summary>A controllable fan and, optionally, a temperature sensor with no hardware behind them.</summary>
internal static class SimulatedHardware
{
    public const string FanId = "sim:fan";
    public const string SensorId = "sim:temperature";

    public static SimulatedBackend Create(bool includeTemperatureSensor) => new(
        includeTemperatureSensor ? [new SimulatedSensor("temperature", 50f)] : [],
        [new SimulatedFan("fan") { Rpm = 1200f }]);
}

internal static class AppFactory
{
    /// <summary>The service's <see cref="TinyFanControlApp"/> wiring, with the state file at <paramref name="statePath"/>.</summary>
    public static TinyFanControlApp Create(string statePath, params IHardwareBackend[] backends) =>
        new(new HardwareRuntime(backends), new AppStateStore(statePath));

    /// <summary>The app, opened on <paramref name="machine"/> with one curve per fan it can drive, all on its first sensor.</summary>
    /// <param name="probeIntervals">The curves' probe intervals in milliseconds, taken in turn; the default when empty.</param>
    public static async Task<TinyFanControlApp> CreateWithCurvesAsync(string statePath, SimulatedBackend machine, params int[] probeIntervals)
    {
        var app = Create(statePath, machine);
        await app.InitAsync();

        var sensorId = $"{SimulatedBackend.BackendId}:{machine.Sensors[0].LocalId}";
        foreach (var fan in machine.Fans.Where(fan => fan.Control is not SimulatedControl.None))
        {
            var fanId = $"{SimulatedBackend.BackendId}:{fan.LocalId}";
            var probeIntervalMs = probeIntervals.Length == 0 ? FanCurve.DefaultProbeIntervalMs : probeIntervals[app.FanCurves.Count % probeIntervals.Length];
            await app.SaveFanCurveAsync(new FanCurveDefinition(null, fan.LocalId, sensorId, [fanId], [(30f, 10), (80f, 100)], ProbeIntervalMs: probeIntervalMs));
        }

        return app;
    }

    /// <summary>A unique state file path, so a run never touches the user's real configuration.</summary>
    public static string TempStatePath() =>
        Path.Combine(Path.GetTempPath(), "tfcperf", Guid.NewGuid().ToString("N"), "tinyfancontrol-state.json");

    public static void DeleteState(string statePath)
    {
        var directory = Path.GetDirectoryName(statePath);
        if (directory is not null && Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
