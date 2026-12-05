using System.Diagnostics;
using System.Text.Json;
using FanControl.Core.Models;

namespace FanControl.App.Persistence;

public sealed class FanControlAppPersister : IFanControlPersister
{
    private sealed record class PersistedFanControllerMapping
    {
        public required string FanId { get; init; }
        public required string ControllerId { get; init; }
    }

    private sealed record class PersistedFanCurvePoint
    {
        public required float TemperatureC { get; init; }
        public required int Percentage { get; init; }
    }

    private sealed record class PersistedFanCurve
    {
        public required string FanId { get; init; }
        public required string SensorId { get; init; }
        public float TemperatureHysteresisC { get; init; }
        public int ProbeIntervalMs { get; init; }
        public required IReadOnlyCollection<PersistedFanCurvePoint> Points { get; init; }
    }

    private sealed record class PersistedState
    {
        public required IReadOnlyCollection<PersistedFanCurve> FanCurves { get; init; }
        public required IReadOnlyCollection<PersistedFanControllerMapping> FanControllerMappings { get; init; }
    }

    private static JsonSerializerOptions SerializerOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private const int ErrorSharingViolation = unchecked((int)0x80070020);
    private const int ErrorLockViolation = unchecked((int)0x80070021);

    /// <summary>How long a save keeps retrying while a scanner or indexer holds the state file.</summary>
    private static readonly TimeSpan ReplaceRetryBudget = TimeSpan.FromSeconds(3);

    private string FilePath { get; }
    private SemaphoreSlim WriteGate { get; } = new(1, 1);

    public FanControlAppPersister()
    {
        var appDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var fanControlDirectory = Path.Combine(appDataDirectory, "modern-fan-control");

        FilePath = Path.Combine(fanControlDirectory, "fan-control-state.json");
    }

    public FanControlAppPersister(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(filePath));
        }

        FilePath = filePath;
    }

    public async Task<(IReadOnlyCollection<FanDevice> Fans, IReadOnlyCollection<FanCurve> FanCurves)> RehydrateAsync(
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<FanController> fanControllers,
        IReadOnlyCollection<TemperatureSensor> sensors,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fans);
        ArgumentNullException.ThrowIfNull(fanControllers);
        ArgumentNullException.ThrowIfNull(sensors);

        cancellationToken.ThrowIfCancellationRequested();

        var persistedState = await RehydrateStateAsync(cancellationToken).ConfigureAwait(false);

        var fanControllersById = fanControllers
                .GroupBy(controller => controller.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

        var mappingsByFanId = persistedState.FanControllerMappings
                .GroupBy(mapping => mapping.FanId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last().ControllerId, StringComparer.OrdinalIgnoreCase);

        var configuredFans = fans
                .GroupBy(fan => fan.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last())
                .Select(fan =>
                {
                    if (!mappingsByFanId.TryGetValue(fan.Id, out var controllerId))
                    {
                        return fan;
                    }

                    if (!fanControllersById.TryGetValue(controllerId, out var controller))
                    {
                        return fan;
                    }

                    return fan with { FanController = controller };
                })
                .ToArray();

        var configuredFansById = configuredFans.ToDictionary(fan => fan.Id, StringComparer.OrdinalIgnoreCase);
        var sensorsById = sensors
                .GroupBy(sensor => sensor.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

        var fanCurvesByFanId = new Dictionary<string, FanCurve>(StringComparer.OrdinalIgnoreCase);

        foreach (var persistedCurve in persistedState.FanCurves)
        {
            if (!configuredFansById.TryGetValue(persistedCurve.FanId, out var fan))
            {
                continue;
            }

            if (!sensorsById.TryGetValue(persistedCurve.SensorId, out var sensor))
            {
                continue;
            }

            if (!fan.IsControllable)
            {
                continue;
            }

            try
            {
                fanCurvesByFanId[fan.Id] = new FanCurve(
                    fan,
                    sensor,
                    persistedCurve.Points.Select(p => (p.TemperatureC, p.Percentage)),
                    persistedCurve.TemperatureHysteresisC,
                    persistedCurve.ProbeIntervalMs);
            }
            catch (ArgumentException)
            {
                continue;
            }
            catch (InvalidOperationException)
            {
                continue;
            }
        }

        return (configuredFans, fanCurvesByFanId.Values.ToArray());
    }

    public async Task PersistAsync(
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<TemperatureSensor> sensors,
        IReadOnlyCollection<FanCurve> fanCurves,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fans);
        ArgumentNullException.ThrowIfNull(sensors);
        ArgumentNullException.ThrowIfNull(fanCurves);

        cancellationToken.ThrowIfCancellationRequested();

        var sensorIds = new HashSet<string>(sensors.Select(sensor => sensor.Id), StringComparer.OrdinalIgnoreCase);
        var persistedFanCurves = fanCurves
                .Where(fanCurve => sensorIds.Contains(fanCurve.Sensor.Id))
                .Select(fanCurve =>
                {
                    return new PersistedFanCurve
                    {
                        FanId = fanCurve.Fan.Id,
                        SensorId = fanCurve.Sensor.Id,
                        TemperatureHysteresisC = fanCurve.TemperatureHysteresisC,
                        ProbeIntervalMs = fanCurve.ProbeIntervalMs,
                        Points = fanCurve.Points.Select(p => new PersistedFanCurvePoint { TemperatureC = p.TemperatureC, Percentage = p.Percentage }).ToArray()
                    };
                })
                .ToArray();

        var persistedMappings = fans
                .Where(fan => fan.FanController is not null)
                .Select(fan => new PersistedFanControllerMapping
                {
                    FanId = fan.Id,
                    ControllerId = fan.FanController!.Id
                })
                .GroupBy(mapping => mapping.FanId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last())
                .ToArray();

        var persistedState = new PersistedState
        {
            FanCurves = persistedFanCurves,
            FanControllerMappings = persistedMappings
        };

        var directoryPath = Path.GetDirectoryName(FilePath)
            ?? throw new InvalidOperationException("Cannot determine persistence directory path.");
        Directory.CreateDirectory(directoryPath);

        // Saves can now overlap (a change during shutdown); they share the temp file, so take turns.
        await WriteGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var tempPath = Path.Combine(directoryPath, $".{Path.GetFileName(FilePath)}.tmp");
            await using (var stream = File.Create(tempPath))
            {
                await JsonSerializer.SerializeAsync(stream, persistedState, SerializerOptions, cancellationToken)
                    .ConfigureAwait(false);

                // Make the bytes durable before the rename publishes them, so a power loss can't leave an empty state file.
                stream.Flush(flushToDisk: true);
            }

            await ReplaceWithRetryAsync(tempPath, FilePath, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            WriteGate.Release();
        }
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

    private async Task<PersistedState> RehydrateStateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(FilePath))
        {
            return new PersistedState
            {
                FanCurves = Array.Empty<PersistedFanCurve>(),
                FanControllerMappings = Array.Empty<PersistedFanControllerMapping>()
            };
        }

        await using var stream = File.OpenRead(FilePath);
        var persistedState = await JsonSerializer
            .DeserializeAsync<PersistedState>(stream, SerializerOptions, cancellationToken)
                .ConfigureAwait(false);

        ArgumentNullException.ThrowIfNull(persistedState);

        return persistedState;
    }
}
