using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using TinyFanControl.App;
using TinyFanControl.Core.Models;
using TinyFanControl.Storage;

namespace TinyFanControl.Persistence;

/// <remarks>A struct, so that the serializer refuses null for one.</remarks>
internal readonly record struct PersistedFanCurvePoint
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

/// <summary>The id alone, which a curve that can't be used may still have.</summary>
internal sealed record class PersistedCurveId(Guid? Id);

/// <summary>
/// An entry of the saved curves. It is read as the JSON it is, so that a damaged one doesn't make the whole file unreadable;
/// it is written from a curve, or as the JSON it was.
/// </summary>
[JsonConverter(typeof(PersistedCurveEntryConverter))]
internal union PersistedCurveEntry(PersistedCurve, JsonElement);

internal sealed class PersistedCurveEntryConverter : JsonConverter<PersistedCurveEntry>
{
    public override PersistedCurveEntry Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        JsonElement.ParseValue(ref reader);

    public override void Write(Utf8JsonWriter writer, PersistedCurveEntry value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case PersistedCurve curve:
                JsonSerializer.Serialize(writer, curve, PersistedCurveContext.Default.PersistedCurve);
                break;
            case JsonElement json:
                // The bytes as they were read: a string that isn't valid text would throw or change if it were written again.
                writer.WriteRawValue(JsonMarshal.GetRawUtf8Value(json), skipInputValidation: true);
                break;
        }
    }
}

internal sealed record class PersistedAppState
{
    public IReadOnlyCollection<PersistedCurveEntry> Curves { get => field ?? []; init; }

    /// <summary>The fans whose mode is not the default, <see cref="FanMode.Curve"/>, by id.</summary>
    public IReadOnlyDictionary<string, FanMode> FanModes { get => field ?? new Dictionary<string, FanMode>(); init; }

    public string? ThermalProfileId { get; init; }
}

public sealed class AppStateStore : IAppStateStore
{
    private string FilePath { get; }

    private ILogger? Logger { get; }

    /// <summary>
    /// Curves saved for sensors that aren't there right now, or past <see cref="TinyFanControlState.MaxFanCurves"/>: every
    /// persist writes them again, so a backend that fails to open once doesn't cost the user their curves.
    /// </summary>
    private IReadOnlyCollection<PersistedCurve> missingCurves = [];

    /// <summary>The same for fans of curves that were restored, while those fans are missing or only monitored.</summary>
    private Dictionary<Guid, string[]> missingFanIds = [];

    /// <summary>
    /// Curves that can't be used, as they were read: every persist writes them again, for someone to repair, until another
    /// curve has their id.
    /// </summary>
    private IReadOnlyCollection<JsonElement> unusableCurves = [];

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

        var persistedState = await ReadStateAsync(cancellationToken).ConfigureAwait(false);

        var fansById = fans
            .GroupBy(fan => fan.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);
        var sensorsById = sensors
            .GroupBy(sensor => sensor.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

        var curves = new List<FanCurve>();
        var curveIds = new HashSet<Guid>();

        var curvesToKeep = new List<PersistedCurve>();
        var fanIdsToKeep = new Dictionary<Guid, string[]>();
        var unusable = new List<JsonElement>();

        // A fan that is there but can't be controlled now counts as missing: it keeps its place in its curves until it can again.
        FanDevice? ControllableFan(string fanId) => fansById.TryGetValue(fanId, out var fan) && fan.IsControllable ? fan : null;

        foreach (var json in persistedState.Curves.Select(entry => (JsonElement)entry.Value!))
        {
            try
            {
                // A null holds nothing to use or to keep.
                if (json.Deserialize(PersistedCurveContext.Default.PersistedCurve) is not { } persistedCurve)
                    continue;

                // Older versions accepted more: such a curve is brought within the limits, not lost.
                persistedCurve = persistedCurve with
                {
                    TemperatureHysteresisC = Math.Min(persistedCurve.TemperatureHysteresisC, FanCurve.MaximumTemperatureHysteresisC),
                    ProbeIntervalMs = Math.Clamp(persistedCurve.ProbeIntervalMs, FanCurve.MinimumProbeIntervalMs, FanCurve.MaximumProbeIntervalMs),
                    Points = ToPersisted(FanCurve.ReducePoints(persistedCurve.Points.Select(point => (point.TemperatureC, point.Percentage)))),
                };

                // Made for a missing sensor too, so that what is kept for it is as valid as what is restored.
                var sensor = sensorsById.GetValueOrDefault(persistedCurve.SensorId);
                var curve = new FanCurve(
                    persistedCurve.Name,
                    sensor ?? new TemperatureSensor(persistedCurve.SensorId),
                    // A fan follows one curve; the first curve that claims it keeps it.
                    persistedCurve.FanIds.Select(ControllableFan).OfType<FanDevice>().Except(curves.SelectMany(claimed => claimed.Fans)),
                    persistedCurve.Points.Select(point => (point.TemperatureC, point.Percentage)),
                    persistedCurve.TemperatureHysteresisC,
                    persistedCurve.ProbeIntervalMs,
                    persistedCurve.Id,
                    time);

                if (sensor is null)
                {
                    curvesToKeep.Add(persistedCurve);
                }
                else if (curves.Count == TinyFanControlState.MaxFanCurves && !curveIds.Contains(curve.Id))
                {
                    Logger?.LogError("The saved fan curve {Name} is left out: there can be at most {Max}. It stays in {Path}.", curve.Name, TinyFanControlState.MaxFanCurves, FilePath);
                    curvesToKeep.Add(persistedCurve);
                }
                else if (curveIds.Add(curve.Id))
                {
                    curves.Add(curve);
                    fanIdsToKeep[curve.Id] = [.. persistedCurve.FanIds.Where(fanId => ControllableFan(fanId) is null)];
                }
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException)
            {
                Logger?.LogError(exception, "A saved fan curve is not valid, and is left out. It stays in {Path} as it is, unless another curve has its id.", FilePath);
                unusable.Add(json);
            }
        }

        var autoFanIds = persistedState.FanModes
            .Where(entry => entry.Value is FanMode.Auto)
            .Select(entry => fansById.TryGetValue(entry.Key, out var fan) ? fan.Id : entry.Key)
            .ToArray();

        missingCurves = curvesToKeep;
        missingFanIds = fanIdsToKeep;
        unusableCurves = WithoutIds(unusable, [.. curveIds, .. curvesToKeep.Select(curve => curve.Id)]);

        return new TinyFanControlState(curves, autoFanIds, persistedState.ThermalProfileId);
    }

    public async Task PersistAsync(TinyFanControlState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);

        // Forget a moved fan in both caches so deleting its new curve cannot restore the old assignment.
        var assignedFanIds = state.FanCurves.SelectMany(fanCurve => fanCurve.Fans).Select(fan => fan.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] Unassigned(IEnumerable<string> ids) => [.. ids.Where(id => !assignedFanIds.Contains(id))];
        foreach (var (curveId, ids) in missingFanIds)
            missingFanIds[curveId] = Unassigned(ids);
        missingCurves = [.. missingCurves.Select(curve => curve with { FanIds = Unassigned(curve.FanIds) })];

        // For good: deleting the curve that took the id must not bring back the one it replaced.
        unusableCurves = WithoutIds(unusableCurves, [.. state.FanCurves.Select(fanCurve => fanCurve.Id)]);

        var persistedCurves = state.FanCurves
            .Select(fanCurve => new PersistedCurve
            {
                Id = fanCurve.Id,
                Name = fanCurve.Name,
                SensorId = fanCurve.Sensor.Id,
                FanIds = [.. fanCurve.Fans.Select(fan => fan.Id), .. missingFanIds.GetValueOrDefault(fanCurve.Id, [])],
                TemperatureHysteresisC = fanCurve.TemperatureHysteresisC,
                ProbeIntervalMs = fanCurve.ProbeIntervalMs,
                Points = ToPersisted(fanCurve.Points),
            })
            .ToArray();

        var persistedState = new PersistedAppState
        {
            Curves = [.. persistedCurves, .. missingCurves, .. unusableCurves],
            FanModes = state.AutoFanIds.ToDictionary(fanId => fanId, _ => FanMode.Auto, StringComparer.OrdinalIgnoreCase),
            ThermalProfileId = state.ThermalProfileId,
        };

        await StoreFile.WriteAsync(FilePath, persistedState, PersistenceContext.Default.PersistedAppState, cancellationToken)
            .ConfigureAwait(false);
    }

    private static PersistedFanCurvePoint[] ToPersisted(IEnumerable<(float TemperatureC, int Percentage)> points) =>
        [.. points.Select(point => new PersistedFanCurvePoint { TemperatureC = point.TemperatureC, Percentage = point.Percentage })];

    private static Guid? IdOf(JsonElement json)
    {
        try
        {
            return json.Deserialize(PersistedCurveContext.Default.PersistedCurveId)?.Id;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement[] WithoutIds(IEnumerable<JsonElement> curves, HashSet<Guid> ids) =>
        [.. curves.Where(json => IdOf(json) is not { } id || !ids.Contains(id))];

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
            await StoreFile.ReplaceAsync(FilePath, movedTo, cancellationToken).ConfigureAwait(false);
            Logger?.LogError(exception, "Nothing saved could be restored: the file can't be read. It is now {Path}.", movedTo);
            return new PersistedAppState();
        }
    }
}
