using FanControl.App.Persistence;
using FanControl.App.UseCases;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.UseCases;

public sealed class AttachFanCurveUseCaseTests
{
    [Fact]
    public async Task ExecuteAsync_ReplacesExistingCurveForFanAndPersistsSnapshot()
    {
        var controllerA = new FanController("control-a")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };
        var controllerB = new FanController("control-b")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };

        var fan1 = new FanDevice("fan-1") { FanController = controllerA };
        var fan2 = new FanDevice("fan-2") { FanController = controllerB };

        var sensor1 = new TemperatureSensor("sensor-1");
        var sensor2 = new TemperatureSensor("sensor-2");

        var existingFan1Curve = new FanCurve(fan1, sensor1, [(20f, 30), (50f, 70)]);
        var existingFan2Curve = new FanCurve(fan2, sensor2, [(25f, 40), (55f, 85)]);

        var persister = new TestPersister();
        var useCase = new AttachFanCurveUseCase(persister);

        var output = await useCase.ExecuteAsync(new AttachFanCurveInput(
                    "fan-1",
                    "sensor-2",
                    [(22f, 35), (60f, 90)],
                    1.5f,
                     2500,
                    [fan1, fan2],
                    [sensor1, sensor2],
                    [existingFan1Curve, existingFan2Curve]));

        Assert.Equal("fan-1", output.FanCurve.Fan.Id);
        Assert.Equal("sensor-2", output.FanCurve.Sensor.Id);
        Assert.Equal(1.5f, output.FanCurve.TemperatureHysteresisC);
        Assert.Equal(2500, output.FanCurve.ProbeIntervalMs);

        Assert.Equal(2, output.FanCurves.Count);
        Assert.Single(output.FanCurves, curve => curve.Fan.Id == "fan-1");
        Assert.Single(output.FanCurves, curve => curve.Fan.Id == "fan-2");

        Assert.NotNull(persister.PersistedSnapshot);
        Assert.Equal(2, persister.PersistedSnapshot!.FanCurves.Count);
        Assert.Equal(2, persister.PersistedSnapshot.FanControllerMappings.Count);
        Assert.Contains(persister.PersistedSnapshot.FanControllerMappings, mapping => mapping.fanId == "fan-1" && mapping.controllerId == "control-a");
        Assert.Contains(persister.PersistedSnapshot.FanControllerMappings, mapping => mapping.fanId == "fan-2" && mapping.controllerId == "control-b");
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenFanIsNotControllable()
    {
        var fan = new FanDevice("fan-1") { FanController = null };
        var sensor = new TemperatureSensor("sensor-1");

        var persister = new TestPersister();
        var useCase = new AttachFanCurveUseCase(persister);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => useCase.ExecuteAsync(new AttachFanCurveInput(
                    "fan-1",
                    "sensor-1",
                    [(20f, 30), (50f, 70)],
                    0f,
                     FanCurve.DefaultProbeIntervalMs,
                    [fan],
                    [sensor],
                    [])));

        Assert.Contains("not controllable", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(persister.PersistedSnapshot);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenSensorIsMissing()
    {
        var controller = new FanController("control-a")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };
        var fan = new FanDevice("fan-1") { FanController = controller };

        var persister = new TestPersister();
        var useCase = new AttachFanCurveUseCase(persister);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => useCase.ExecuteAsync(new AttachFanCurveInput(
                    "fan-1",
                    "sensor-missing",
                    [(20f, 30), (50f, 70)],
                    0f,
                     FanCurve.DefaultProbeIntervalMs,
                    [fan],
                    [new TemperatureSensor("sensor-1")],
                    [])));

        Assert.Contains("was not found", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(persister.PersistedSnapshot);
    }

    private sealed class TestPersister : IFanControlPersister
    {
        public FanControlAppSnapshot? PersistedSnapshot { get; private set; }

        public Task PersistAsync(FanControlAppSnapshot snapshot)
        {
            PersistedSnapshot = snapshot;
            return Task.CompletedTask;
        }

        public Task<FanControlAppSnapshot> RehydrateAsync()
        {
            return Task.FromResult(new FanControlAppSnapshot
            {
                FanCurves = [],
                FanControllerMappings = []
            });
        }
    }
}
