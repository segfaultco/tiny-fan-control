using System.Globalization;
using FanControl.App;
using FanControl.App.Abstractions;
using FanControl.App.Hardware;
using FanControl.App.Persistence;
using FanControl.App.UseCases;
using FanControl.Core.Hardware;
using FanControl.Hardware.Simulation;

namespace FanControl.Perf;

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

    public int Int(string name, int defaultValue, int min = 1)
    {
        if (!_values.TryGetValue(name, out var raw)) return defaultValue;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < min)
        {
            throw new UsageException($"--{name} needs an integer >= {min}.");
        }

        return value;
    }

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
    /// <summary>The service's <see cref="FanControlApp"/> wiring, with the state file at <paramref name="statePath"/>.</summary>
    public static FanControlApp Create(string statePath, params IHardwareBackend[] backends) =>
        new(
            new HardwareRuntime(backends),
            new FanControlAppPersister(statePath),
            new AttachFanControllerUseCase(),
            new SaveFanCurveUseCase());

    /// <summary>The app, opened on <paramref name="machine"/> with one curve per fan it can drive, all on its first sensor.</summary>
    public static async Task<FanControlApp> CreateWithCurvesAsync(string statePath, SimulatedBackend machine)
    {
        var app = Create(statePath, machine);
        await app.InitAsync();

        var sensorId = $"{SimulatedBackend.BackendId}:{machine.Sensors[0].LocalId}";
        foreach (var fan in machine.Fans.Where(fan => fan.Control is not SimulatedControl.None))
        {
            var fanId = $"{SimulatedBackend.BackendId}:{fan.LocalId}";
            await app.SaveFanCurveAsync(new FanCurveDefinition(null, fan.LocalId, sensorId, [fanId], [(30f, 10), (80f, 100)]));
        }

        return app;
    }

    /// <summary>A unique state file path, so a run never touches the user's real configuration.</summary>
    public static string TempStatePath() =>
        Path.Combine(Path.GetTempPath(), "fcperf", Guid.NewGuid().ToString("N"), "fan-control-state.json");

    public static void DeleteState(string statePath)
    {
        var directory = Path.GetDirectoryName(statePath);
        if (directory is not null && Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
