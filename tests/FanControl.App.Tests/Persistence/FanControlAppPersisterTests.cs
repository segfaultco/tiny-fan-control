using FanControl.App.Persistence;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.Persistence;

public sealed class FanControlAppPersisterTests
{
    [Fact]
    public async Task RehydrateAsync_RestoresMappedFansAndFanCurves()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var persister = new FanControlAppPersister(stateFilePath);
            var controller = new FanController("/gpu/control/1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            };
            var persistedFan = new FanDevice("/gpu/fan/1") { FanController = controller };
            var sensor = new TemperatureSensor("sensor-gpu");
            var fanCurve = new FanCurve(
                persistedFan,
                sensor,
                [(20f, 30)],
                FanCurve.DefaultTemperatureHysteresisC);

            await persister.PersistAsync([persistedFan], [sensor], [fanCurve]);

            var rehydrated = await persister.RehydrateAsync(
                [new FanDevice("/gpu/fan/1")],
                [controller],
                [sensor]);

            var restoredFan = Assert.Single(rehydrated.Fans);
            Assert.Equal("/gpu/control/1", restoredFan.FanController?.Id);

            var restoredCurve = Assert.Single(rehydrated.FanCurves);
            Assert.Equal("/gpu/fan/1", restoredCurve.Fan.Id);
            Assert.Equal("sensor-gpu", restoredCurve.Sensor.Id);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task RehydrateAsync_SkipsFanCurveWhenSensorNoLongerExists()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var persister = new FanControlAppPersister(stateFilePath);
            var controller = new FanController("/gpu/control/1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            };
            var persistedFan = new FanDevice("/gpu/fan/1") { FanController = controller };
            var sensor = new TemperatureSensor("sensor-gpu");
            var fanCurve = new FanCurve(
                persistedFan,
                sensor,
                [(20f, 30)],
                FanCurve.DefaultTemperatureHysteresisC);

            await persister.PersistAsync([persistedFan], [sensor], [fanCurve]);

            var rehydrated = await persister.RehydrateAsync(
                [new FanDevice("/gpu/fan/1")],
                [controller],
                []);

            var restoredFan = Assert.Single(rehydrated.Fans);
            Assert.Equal("/gpu/control/1", restoredFan.FanController?.Id);
            Assert.Empty(rehydrated.FanCurves);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task PersistAsync_SucceedsWhileAScannerBrieflyHoldsTheStateFile()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var persister = new FanControlAppPersister(stateFilePath);
            var fan = new FanDevice("/gpu/fan/1") { FanController = new FanController("/gpu/control/1") };
            var sensor = new TemperatureSensor("sensor-gpu");
            await persister.PersistAsync([fan], [sensor], []);

            // Like Defender or the Search indexer: open for read, without FILE_SHARE_DELETE, for a moment.
            var holder = new FileStream(stateFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            _ = Task.Delay(300).ContinueWith(_ => holder.Dispose());

            await persister.PersistAsync([fan], [sensor], [new FanCurve(fan, sensor, [(20f, 30)])]);

            var rehydrated = await persister.RehydrateAsync([fan], [fan.FanController!], [sensor]);
            Assert.Single(rehydrated.FanCurves);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    private static string GetTempStateFilePath()
    {
        var tempDirectoryPath = Path.Combine(Path.GetTempPath(), "modern-fan-control-tests", Guid.NewGuid().ToString("N"));
        return Path.Combine(tempDirectoryPath, "fan-control-state.json");
    }

    private static void DeleteTempStateFile(string stateFilePath)
    {
        var directoryPath = Path.GetDirectoryName(stateFilePath);
        if (directoryPath is null || !Directory.Exists(directoryPath))
        {
            return;
        }

        Directory.Delete(directoryPath, recursive: true);
    }
}
