using FanControl.App.Persistence;
using FanControl.App.UseCases;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.UseCases;

public sealed class ConfigureHardwareUseCaseTests
{
    [Fact]
    public async Task ExecuteAsync_RehydratesCurvesAndAppliesPersistedAndInferredBindings()
    {
        var gpuController = new FanController("/gpu/control/1")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };
        var sysController = new FanController("/sys/control/2")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };
        var cpuController = new FanController("/cpu/control/3")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };

        var gpuFan = new FanDevice("/gpu/fan/1") { FanController = gpuController };
        var sysFan = new FanDevice("/sys/fan/2") { FanController = sysController };
        var cpuFan = new FanDevice("/cpu/fan/3") { FanController = null };

        var cpuSensor = new TemperatureSensor("sensor-cpu");
        var gpuSensor = new TemperatureSensor("sensor-gpu");

        var persistedCurveOlder = new FanCurve(gpuFan, cpuSensor, [(20f, 30), (50f, 70)], probeIntervalMs: 1500);
        var persistedCurveNewer = new FanCurve(gpuFan, gpuSensor, [(25f, 35), (60f, 90)], probeIntervalMs: 2750);
        var persistedCurveForMissingFan = new FanCurve(new FanDevice("/missing/fan/9") { FanController = new FanController("/missing/control/9") { UpdateSpeedHandler = (_, _) => Task.CompletedTask } }, cpuSensor, [(20f, 40), (55f, 80)]);

        var persister = new TestPersister
        {
            Snapshot = new FanControlAppSnapshot
            {
                FanCurves = [persistedCurveOlder, persistedCurveNewer, persistedCurveForMissingFan],
                FanControllerMappings =
                         [
                                 ("/sys/fan/2", "/sys/control/2"),
                                            ("/missing/fan/10", "/missing/control/10")
                         ]
            }
        };

        var useCase = new ConfigureHardwareUseCase(persister);

        var output = await useCase.ExecuteAsync(new ConfigureHardwareInput(
                    [gpuFan, sysFan, cpuFan],
                    [gpuController, sysController, cpuController],
                    [cpuSensor, gpuSensor]));

        var configuredGpuFan = Assert.Single(output.Fans, fan => fan.Id == "/gpu/fan/1");
        var configuredSysFan = Assert.Single(output.Fans, fan => fan.Id == "/sys/fan/2");
        var configuredCpuFan = Assert.Single(output.Fans, fan => fan.Id == "/cpu/fan/3");

        Assert.Equal("/gpu/control/1", configuredGpuFan.FanController?.Id);
        Assert.Equal("/sys/control/2", configuredSysFan.FanController?.Id);
        Assert.Equal("/cpu/control/3", configuredCpuFan.FanController?.Id);

        var configuredCurve = Assert.Single(output.FanCurves);
        Assert.Equal("/gpu/fan/1", configuredCurve.Fan.Id);
        Assert.Equal("sensor-gpu", configuredCurve.Sensor.Id);
        Assert.Equal(2750, configuredCurve.ProbeIntervalMs);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenCancellationAlreadyRequested()
    {
        var persister = new TestPersister
        {
            Snapshot = new FanControlAppSnapshot
            {
                FanCurves = [],
                FanControllerMappings = []
            }
        };

        var useCase = new ConfigureHardwareUseCase(persister);
        using var cancellationSource = new CancellationTokenSource();
        await cancellationSource.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => useCase.ExecuteAsync(
                    new ConfigureHardwareInput([], [], []),
                    cancellationSource.Token));
    }

    private sealed class TestPersister : IFanControlPersister
    {
        public required FanControlAppSnapshot Snapshot { get; init; }

        public Task PersistAsync(FanControlAppSnapshot snapshot)
        {
            return Task.CompletedTask;
        }

        public Task<FanControlAppSnapshot> RehydrateAsync()
        {
            return Task.FromResult(Snapshot);
        }
    }
}
