using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using TinyFanControl.Core.Models;

namespace TinyFanControl.App.Persistence;

public sealed partial class TinyFanControlAppPersister : ITinyFanControlPersister
{
    private sealed record class PersistedFanCurvePoint
    {
        public required float TemperatureC { get; init; }
        public required int Percentage { get; init; }
    }

    private sealed record class PersistedCurve
    {
        public required Guid Id { get; init; }
        public required string Name { get; init; }
        public required string SensorId { get; init; }
        public required IReadOnlyCollection<string> FanIds { get; init; }
        public float TemperatureHysteresisC { get; init; }
        public int ProbeIntervalMs { get; init; }
        public required IReadOnlyCollection<PersistedFanCurvePoint> Points { get; init; }
    }

    /// <summary>A per-fan curve, as written before curves had names and several fans. Read to migrate, and kept while its devices are missing.</summary>
    private sealed record class PersistedLegacyFanCurve
    {
        public required string FanId { get; init; }
        public required string SensorId { get; init; }
        public float TemperatureHysteresisC { get; init; }
        public int ProbeIntervalMs { get; init; }
        public required IReadOnlyCollection<PersistedFanCurvePoint> Points { get; init; }
    }

    private sealed record class PersistedState
    {
        /// <summary>
        /// 2: device ids start with their backend's id, e.g. <c>lhm:/lpc/nct6798d/0/fan/0</c>. 3: fan modes and the
        /// thermal profile, which older files don't have. Files without the field are version 1.
        /// </summary>
        public int SchemaVersion { get; init; } = 1;

        public IReadOnlyCollection<PersistedCurve> Curves { get; init; } = [];

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyCollection<PersistedLegacyFanCurve>? FanCurves { get; init; }

        /// <summary>The fans whose mode is not the default, <see cref="FanMode.Curve"/>, by id.</summary>
        public IReadOnlyDictionary<string, FanMode> FanModes { get; init; } = new Dictionary<string, FanMode>();

        public string? ThermalProfileId { get; init; }
    }

    private sealed class FanModeJsonConverter() : JsonStringEnumConverter<FanMode>(JsonNamingPolicy.CamelCase);

    [JsonSourceGenerationOptions(
        JsonSerializerDefaults.Web,
        WriteIndented = true,
        Converters = [typeof(FanModeJsonConverter)])]
    [JsonSerializable(typeof(PersistedState))]
    private sealed partial class PersistedStateJsonContext : JsonSerializerContext;

    private const int CurrentSchemaVersion = 3;

    /// <summary>Every device in a version 1 file came from LibreHardwareMonitor, the only backend there was.</summary>
    private const string VersionOneBackendId = "lhm";

    private const int ErrorSharingViolation = unchecked((int)0x80070020);
    private const int ErrorLockViolation = unchecked((int)0x80070021);

    /// <summary>How long a save keeps retrying while a scanner or indexer holds the state file.</summary>
    private static readonly TimeSpan ReplaceRetryBudget = TimeSpan.FromSeconds(3);

    private string FilePath { get; }

    private ILogger? Logger { get; }

    /// <summary>
    /// What the last <see cref="RehydrateAsync"/> found saved for devices that aren't there, or for fans that are there but
    /// can't be controlled now, such as an embedded controller's fan while it is only monitored. Every save writes it again:
    /// otherwise, a backend that fails to open once would cost the user their curves.
    /// </summary>
    private PersistedState missing = new();

    /// <summary>The same for the fans of the curves that were restored, by curve.</summary>
    private Dictionary<Guid, string[]> missingFanIds = [];

    /// <summary>The name of the state file the real hardware's choices are saved to.</summary>
    public const string StateFileName = "tinyfancontrol-state.json";

    public TinyFanControlAppPersister(string filePath, ILogger<TinyFanControlAppPersister>? logger = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(filePath));
        }

        FilePath = filePath;
        Logger = logger;
    }

    public async Task<TinyFanControlState> RehydrateAsync(
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<TemperatureSensor> sensors,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fans);
        ArgumentNullException.ThrowIfNull(sensors);

        cancellationToken.ThrowIfCancellationRequested();

        var persistedState = await RehydrateStateAsync(cancellationToken).ConfigureAwait(false);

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

        void TryAddCurve(Func<FanCurve> create)
        {
            try
            {
                var curve = create();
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

        var missingCurves = new List<PersistedCurve>();
        var missingLegacyCurves = new List<PersistedLegacyFanCurve>();
        missingFanIds = [];
        // A fan that is there but can't be controlled now keeps its place in its curves until it can again.
        bool IsFanMissing(string fanId) => !fansById.TryGetValue(fanId, out var fan) || !fan.IsControllable;

        foreach (var persistedCurve in persistedState.Curves ?? [])
        {
            if (!sensorsById.TryGetValue(persistedCurve.SensorId, out var sensor))
            {
                missingCurves.Add(persistedCurve);
                continue;
            }

            missingFanIds[persistedCurve.Id] = (persistedCurve.FanIds ?? []).Where(IsFanMissing).ToArray();

            TryAddCurve(() => new FanCurve(
                persistedCurve.Name,
                sensor,
                ClaimFans(persistedCurve.FanIds ?? []).ToArray(),
                ToTuples(persistedCurve.Points),
                persistedCurve.TemperatureHysteresisC,
                persistedCurve.ProbeIntervalMs,
                persistedCurve.Id));
        }

        // Each per-fan curve from an older state file becomes a curve named after its fan.
        foreach (var legacyCurve in persistedState.FanCurves ?? [])
        {
            if (!sensorsById.TryGetValue(legacyCurve.SensorId, out var sensor) || IsFanMissing(legacyCurve.FanId))
            {
                missingLegacyCurves.Add(legacyCurve);
                continue;
            }

            if (ClaimFans([legacyCurve.FanId]).FirstOrDefault() is not { } fan)
            {
                continue;
            }

            TryAddCurve(() => new FanCurve(
                fan,
                sensor,
                ToTuples(legacyCurve.Points),
                legacyCurve.TemperatureHysteresisC,
                legacyCurve.ProbeIntervalMs));
        }

        var autoFanIds = (persistedState.FanModes ?? new Dictionary<string, FanMode>())
                .Where(entry => entry.Value is FanMode.Auto)
                .Select(entry => fansById.TryGetValue(entry.Key, out var fan) ? fan.Id : entry.Key)
                .ToArray();

        missing = new PersistedState
        {
            Curves = missingCurves,
            FanCurves = missingLegacyCurves.Count > 0 ? missingLegacyCurves : null,
        };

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
                    Points = fanCurve.Points.Select(p => new PersistedFanCurvePoint { TemperatureC = p.TemperatureC, Percentage = p.Percentage }).ToArray()
                })
                .ToArray();

        var persistedState = new PersistedState
        {
            SchemaVersion = CurrentSchemaVersion,
            // The missing curves come last: a fan that moved to another curve meanwhile stays with it.
            Curves = [.. persistedCurves, .. missing.Curves],
            FanCurves = missing.FanCurves?.Where(legacyCurve => !assignedFanIds.Contains(legacyCurve.FanId)).ToArray() is { Length: > 0 } kept ? kept : null,
            FanModes = state.AutoFanIds.ToDictionary(fanId => fanId, _ => FanMode.Auto, StringComparer.OrdinalIgnoreCase),
            ThermalProfileId = state.ThermalProfileId,
        };

        var directoryPath = Path.GetDirectoryName(FilePath)
            ?? throw new InvalidOperationException("Cannot determine persistence directory path.");
        Directory.CreateDirectory(directoryPath);

        var tempPath = Path.Combine(directoryPath, $".{Path.GetFileName(FilePath)}.tmp");
        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, persistedState, PersistedStateJsonContext.Default.PersistedState, cancellationToken)
                .ConfigureAwait(false);

            // Make the bytes durable before the rename publishes them, so a power loss can't leave an empty state file.
            stream.Flush(flushToDisk: true);
        }

        await ReplaceWithRetryAsync(tempPath, FilePath, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Renames <paramref name="sourcePath"/> over <paramref name="destinationPath"/>, retrying while another process
    /// holds the destination open.
    /// </summary>
    /// <remarks>
    /// Windows Defender, the Search indexer and backup or sync tools open a freshly written file to scan it,
    /// usually without FILE_SHARE_DELETE. While they do, replacing it fails with a sharing violation or access
    /// denied. Those opens last milliseconds to a few hundred, so a short backoff gets through, where a single attempt
    /// failed the save.
    /// </remarks>
    private static async Task ReplaceWithRetryAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromMilliseconds(20);
        var deadline = Stopwatch.GetTimestamp() + (long)(ReplaceRetryBudget.TotalSeconds * Stopwatch.Frequency);

        while (true)
        {
            try
            {
                File.Move(sourcePath, destinationPath, overwrite: true);
                return;
            }
            catch (Exception exception) when (IsTransientLock(exception) && Stopwatch.GetTimestamp() < deadline)
            {
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 250));
        }
    }

    private static bool IsTransientLock(Exception exception) => exception switch
    {
        UnauthorizedAccessException => true,
        IOException { HResult: ErrorSharingViolation or ErrorLockViolation } => true,
        _ => false,
    };

    private static IEnumerable<(float TemperatureC, int Percentage)> ToTuples(IReadOnlyCollection<PersistedFanCurvePoint>? points) =>
        (points ?? []).Select(p => (p.TemperatureC, p.Percentage));

    private async Task<PersistedState> RehydrateStateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(FilePath))
        {
            return new PersistedState();
        }

        try
        {
            await using var stream = File.OpenRead(FilePath);
            var persistedState = await JsonSerializer
                .DeserializeAsync(stream, PersistedStateJsonContext.Default.PersistedState, cancellationToken)
                    .ConfigureAwait(false) ?? throw new JsonException("There is nothing in it.");

            return persistedState.SchemaVersion < 2 ? MigrateFromVersionOne(persistedState) : persistedState;
        }
        catch (JsonException exception)
        {
            // Moved, for someone to repair: the next save would overwrite it.
            var movedTo = $"{FilePath}.unreadable";
            await ReplaceWithRetryAsync(FilePath, movedTo, cancellationToken).ConfigureAwait(false);
            Logger?.LogError(exception, "Nothing saved could be restored: the file can't be read. It is now {Path}.", movedTo);
            return new PersistedState();
        }
    }

    /// <summary>Gives every device id its backend prefix. The file itself is only rewritten by the next save.</summary>
    private static PersistedState MigrateFromVersionOne(PersistedState state)
    {
        static string Migrate(string id) => $"{VersionOneBackendId}:{id}";

        return state with
        {
            SchemaVersion = CurrentSchemaVersion,
            Curves = (state.Curves ?? [])
                .Select(curve => curve with { SensorId = Migrate(curve.SensorId), FanIds = (curve.FanIds ?? []).Select(Migrate).ToArray() })
                .ToArray(),
            FanCurves = state.FanCurves?
                .Select(curve => curve with { SensorId = Migrate(curve.SensorId), FanId = Migrate(curve.FanId) })
                .ToArray(),
        };
    }
}
