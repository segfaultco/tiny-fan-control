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

      FilePath = Path.Combine(fanControlDirectory, "fan-curves.json");
   }

   public async Task<IReadOnlyCollection<FanCurve>> RehydrateAsync()
   {
      if (!File.Exists(FilePath))
      {
         return Array.Empty<FanCurve>();
      }

      await using var stream = File.OpenRead(FilePath);
      var persistedCurves = await JsonSerializer
          .DeserializeAsync<IList<PersistedFanCurveData>>(stream, SerializerOptions)
          .ConfigureAwait(false);

      if (persistedCurves is null)
      {
         return Array.Empty<FanCurve>();
      }

      return persistedCurves
          .Select(persistedCurve => new FanCurve(
              new FanDevice(persistedCurve.FanId),
              new TemperatureSensor(persistedCurve.SensorId),
              persistedCurve.Points.Select(point => (point.TemperatureC, point.Percentage)),
              persistedCurve.TemperatureHysteresisC))
          .ToArray();
   }

   public async Task PersistAsync(IList<FanCurve> fanCurves)
   {
      ArgumentNullException.ThrowIfNull(fanCurves);

      var directoryPath = Path.GetDirectoryName(FilePath)
          ?? throw new InvalidOperationException("Cannot determine persistence directory path.");
      Directory.CreateDirectory(directoryPath);

      var persistedCurves = fanCurves
          .Select(curve => new PersistedFanCurveData
          {
             FanId = curve.Fan.Id,
             SensorId = curve.Sensor.Id,
             TemperatureHysteresisC = curve.TemperatureHysteresisC,
             Points = curve.Points
                  .Select(point => new PersistedFanCurvePointData
                  {
                     TemperatureC = point.TemperatureC,
                     Percentage = point.Percentage
                  })
                  .ToArray()
          })
          .ToArray();

      var tempPath = Path.Combine(directoryPath, $".{Path.GetFileName(FilePath)}.tmp");
      await using (var stream = File.Create(tempPath))
      {
         await JsonSerializer.SerializeAsync(stream, persistedCurves, SerializerOptions)
             .ConfigureAwait(false);
      }

      File.Move(tempPath, FilePath, true);
   }

   private sealed record class PersistedFanCurveData
   {
      public required string FanId { get; init; }
      public required string SensorId { get; init; }
      public float TemperatureHysteresisC { get; init; }
      public required IReadOnlyCollection<PersistedFanCurvePointData> Points { get; init; }
   }

   private sealed record class PersistedFanCurvePointData
   {
      public float TemperatureC { get; init; }
      public int Percentage { get; init; }
   }
}
