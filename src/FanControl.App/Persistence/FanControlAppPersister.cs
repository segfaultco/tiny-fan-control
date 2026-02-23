using System.Text.Json;
using FanControl.Core.Models;

namespace FanControl.App.Persistence;

public sealed class FanControlAppPersister : IFanControlPersister
{
    private static JsonSerializerOptions SerializerOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private string FilePath { get; }

    public FanControlAppPersister()
    {
        var appDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var fanControlDirectory = Path.Combine(appDataDirectory, "modern-fan-control");

        FilePath = Path.Combine(fanControlDirectory, "fan-control-state.json");
    }

    public async Task<FanControlAppSnapshot> RehydrateAsync()
    {
        if (!File.Exists(FilePath))
        {
            return new FanControlAppSnapshot
            {
                FanCurves = Array.Empty<FanCurve>(),
                FanControllerMappings = Array.Empty<(string fanId, string controllerId)>()
            };
        }

        await using var stream = File.OpenRead(FilePath);
        var persistedState = await JsonSerializer
                .DeserializeAsync<PersistedFanControlStateData>(stream, SerializerOptions)
                .ConfigureAwait(false);

        ArgumentNullException.ThrowIfNull(persistedState);

        var fanCurves = persistedState.FanCurves
                 .Select(persistedCurve =>
                 {
                     return new FanCurve(
                                new FanDevice(persistedCurve.FanId),
                                new TemperatureSensor(persistedCurve.SensorId),
                                persistedCurve.Points.Select(point => (point.TemperatureC, point.Percentage)),
                                persistedCurve.TemperatureHysteresisC,
                                persistedCurve.ProbeIntervalMs);
                 })
                .ToArray();

        return new FanControlAppSnapshot
        {
            FanCurves = fanCurves,
            FanControllerMappings = persistedState.FanControllerBindings
                     .Select(binding => (binding.FanId, binding.ControllerId))
                     .ToArray()
        };
    }

    public async Task PersistAsync(FanControlAppSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var directoryPath = Path.GetDirectoryName(FilePath)
                ?? throw new InvalidOperationException("Cannot determine persistence directory path.");
        Directory.CreateDirectory(directoryPath);

        var persistedState = new PersistedFanControlStateData
        {
            FanCurves = snapshot.FanCurves
                .Select(curve => new PersistedFanCurveData
                {
                    FanId = curve.Fan.Id,
                    SensorId = curve.Sensor.Id,
                    TemperatureHysteresisC = curve.TemperatureHysteresisC,
                    ProbeIntervalMs = curve.ProbeIntervalMs,
                    Points = curve.Points
                                .Select(point => new PersistedFanCurvePointData
                                {
                                    TemperatureC = point.TemperatureC,
                                    Percentage = point.Percentage
                                })
                                .ToArray()
                })
                .ToArray(),
            FanControllerBindings = snapshot.FanControllerMappings
                     .Select(mapping => new PersistedFanControllerBindingData
                     {
                         FanId = mapping.fanId,
                         ControllerId = mapping.controllerId
                     })
                     .ToArray()
        };

        var tempPath = Path.Combine(directoryPath, $".{Path.GetFileName(FilePath)}.tmp");
        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, persistedState, SerializerOptions)
                    .ConfigureAwait(false);
        }

        File.Move(tempPath, FilePath, true);
    }

    private sealed record class PersistedFanControlStateData
    {
        public required IReadOnlyCollection<PersistedFanCurveData> FanCurves { get; init; }
        public required IReadOnlyCollection<PersistedFanControllerBindingData> FanControllerBindings { get; init; }
    }

    private sealed record class PersistedFanControllerBindingData
    {
        public required string FanId { get; init; }
        public required string ControllerId { get; init; }
    }

    private sealed record class PersistedFanCurveData
    {
        public required string FanId { get; init; }
        public required string SensorId { get; init; }
        public float TemperatureHysteresisC { get; init; }
        public int ProbeIntervalMs { get; init; }
        public required IReadOnlyCollection<PersistedFanCurvePointData> Points { get; init; }
    }

    private sealed record class PersistedFanCurvePointData
    {
        public float TemperatureC { get; init; }
        public int Percentage { get; init; }
    }
}
