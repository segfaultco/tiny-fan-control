using System.Text.Json;
using Microsoft.Extensions.Logging;
using TinyFanControl.App;
using TinyFanControl.Core.Models;
using TinyFanControl.Storage;

namespace TinyFanControl.Persistence;

internal sealed record class PersistedFanCurvePoint
{
    public required float TemperatureC { get; init; }
    public required int Percentage { get; init; }
}

internal sealed record class PersistedCurve
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string SensorId { get; init; }
    public required IReadOnlyCollection<string> FanIds { get; init; }
    public float TemperatureHysteresisC { get; init; }
    public int ProbeIntervalMs { get; init; }
    public required IReadOnlyCollection<PersistedFanCurvePoint> Points { get; init; }
}

internal sealed record class PersistedAppState
{
    public IReadOnlyCollection<PersistedCurve> Curves { get; init; } = [];

    /// <summary>The fans whose mode is not the default, <see cref="FanMode.Curve"/>, by id.</summary>
    public IReadOnlyDictionary<string, FanMode> FanModes { get; init; } = new Dictionary<string, FanMode>();

    public string? ThermalProfileId { get; init; }
}

public sealed class AppStateStore : IAppStateStore
{
    private string FilePath { get; }

    private ILogger? Logger { get; }

    /// <summary>
    /// Curves saved for sensors that aren't there right now: every persist writes them again so a backend that fails to
    /// open once doesn't cost the user their curves.
    /// </summary>
    private IReadOnlyCollection<PersistedCurve> missingCurves = [];

    /// <summary>The same for fans of curves that were restored, while those fans are missing or only monitored.</summary>
    private Dictionary<Guid, string[]> missingFanIds = [];

    /// <summary>The name of the state file the real hardware's choices are saved to.</summary>
    public const string StateFileName = "tinyfancontrol-state.json";

    private readonly TimeProvider? time;

    /// <param name="filePath">The state file.</param>
    /// <param name="logger">Where it logs.</param>
    /// <param name="time">The clock of the curves it restores; tests pass one they move.</param>
    public AppStateStore(string filePath, ILogger<AppStateStore>? logger = null, TimeProvider? time = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(filePath));
        }

        FilePath = filePath;
        Logger = logger;
        this.time = time;
    }

    public async Task<TinyFanControlState> RehydrateAsync(
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<TemperatureSensor> sensors,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fans);
        ArgumentNullException.ThrowIfNull(sensors);

        cancellationToken.ThrowIfCancellationRequested();

        var persistedState = await ReadStateAsync(cancellationToken).ConfigureAwait(false);

        var fansById = fans
            .GroupBy(fan => fan.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);
        var sensorsById = sensors
            .GroupBy(sensor => sensor.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

        var curves = new List<FanCurve>();
        var curveIds = new HashSet<Guid>();

        // A fan follows one curve; the first curve that claims it keeps it.
        var claimedFanIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        IEnumerable<FanDevice> ClaimFans(IEnumerable<string> fanIds)
        {
            foreach (var fanId in fanIds)
            {
                if (fansById.TryGetValue(fanId, out var fan) && fan.IsControllable && claimedFanIds.Add(fan.Id))
                {
                    yield return fan;
                }
            }
        }

        var keptMissingCurves = new List<PersistedCurve>();
        missingFanIds = [];
        // A fan that is there but can't be controlled now keeps its place in its curves until it can again.
        bool IsFanMissing(string fanId) => !fansById.TryGetValue(fanId, out var fan) || !fan.IsControllable;

        foreach (var persistedCurve in persistedState.Curves ?? [])
        {
            if (!sensorsById.TryGetValue(persistedCurve.SensorId, out var sensor))
            {
                keptMissingCurves.Add(persistedCurve);
                continue;
            }

            missingFanIds[persistedCurve.Id] = (persistedCurve.FanIds ?? []).Where(IsFanMissing).ToArray();

            try
            {
                var curve = new FanCurve(
                    persistedCurve.Name,
                    sensor,
                    ClaimFans(persistedCurve.FanIds ?? []).ToArray(),
                    ToTuples(persistedCurve.Points),
                    // Older versions accepted more: such a curve is brought within the limits, not lost.
                    Math.Min(persistedCurve.TemperatureHysteresisC, FanCurve.MaximumTemperatureHysteresisC),
                    Math.Clamp(persistedCurve.ProbeIntervalMs, FanCurve.MinimumProbeIntervalMs, FanCurve.MaximumProbeIntervalMs),
                    persistedCurve.Id,
                    time);
                if (curveIds.Add(curve.Id))
                {
                    curves.Add(curve);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                Logger?.LogError(exception, "A saved fan curve is not valid, and is left out.");
            }
        }

        var autoFanIds = (persistedState.FanModes ?? new Dictionary<string, FanMode>())
            .Where(entry => entry.Value is FanMode.Auto)
            .Select(entry => fansById.TryGetValue(entry.Key, out var fan) ? fan.Id : entry.Key)
            .ToArray();

        missingCurves = keptMissingCurves;

        return new TinyFanControlState(curves, autoFanIds, persistedState.ThermalProfileId);
    }

    public async Task PersistAsync(TinyFanControlState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);

        cancellationToken.ThrowIfCancellationRequested();

        // A fan the user gave to a curve now leaves whatever curve kept it while it was missing.
        var assignedFanIds = state.FanCurves.SelectMany(fanCurve => fanCurve.Fans).Select(fan => fan.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var persistedCurves = state.FanCurves
            .Select(fanCurve => new PersistedCurve
            {
                Id = fanCurve.Id,
                Name = fanCurve.Name,
                SensorId = fanCurve.Sensor.Id,
                FanIds = [.. fanCurve.Fans.Select(fan => fan.Id), .. missingFanIds.GetValueOrDefault(fanCurve.Id, []).Where(fanId => !assignedFanIds.Contains(fanId))],
                TemperatureHysteresisC = fanCurve.TemperatureHysteresisC,
                ProbeIntervalMs = fanCurve.ProbeIntervalMs,
                Points = fanCurve.Points.Select(p => new PersistedFanCurvePoint { TemperatureC = p.TemperatureC, Percentage = p.Percentage }).ToArray(),
            })
            .ToArray();

        var persistedState = new PersistedAppState
        {
            // The missing curves come last: a fan that moved to another curve meanwhile stays with it.
            Curves = [.. persistedCurves, .. missingCurves],
            FanModes = state.AutoFanIds.ToDictionary(fanId => fanId, _ => FanMode.Auto, StringComparer.OrdinalIgnoreCase),
            ThermalProfileId = state.ThermalProfileId,
        };

        await StoreFile.WriteAsync(FilePath, persistedState, PersistenceContext.Default.PersistedAppState, cancellationToken)
            .ConfigureAwait(false);
    }

    private static IEnumerable<(float TemperatureC, int Percentage)> ToTuples(IReadOnlyCollection<PersistedFanCurvePoint>? points) =>
        (points ?? []).Select(p => (p.TemperatureC, p.Percentage));

    private async Task<PersistedAppState> ReadStateAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await StoreFile.ReadAsync(FilePath, PersistenceContext.Default.PersistedAppState, cancellationToken)
                .ConfigureAwait(false) ?? new PersistedAppState();
        }
        catch (JsonException exception)
        {
            // Moved, for someone to repair: the next save would overwrite it.
            var movedTo = $"{FilePath}.unreadable";
            await StoreFile.ReplaceWithRetryAsync(FilePath, movedTo, cancellationToken).ConfigureAwait(false);
            Logger?.LogError(exception, "Nothing saved could be restored: the file can't be read. It is now {Path}.", movedTo);
            return new PersistedAppState();
        }
    }
}
