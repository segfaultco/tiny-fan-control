using FanControl.App.Persistence;
using FanControl.App.UseCases;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.UseCases;

public sealed class AttachFanControllerUseCaseTests
{
    [Fact]
    public async Task ExecuteAsync_RebindsControllerAndPersistsMappings()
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
        var fan2 = new FanDevice("fan-2") { FanController = null };
        var fan3 = new FanDevice("fan-3") { FanController = controllerB };

        var sensor = new TemperatureSensor("sensor-1");
        var curve = new FanCurve(
                fan3,
                sensor,
                [(20f, 30), (50f, 80)]);

        var persister = new TestPersister();
        var useCase = new AttachFanControllerUseCase(persister);

        var output = await useCase.ExecuteAsync(new AttachFanControllerInput(
                "FAN-2",
                "CONTROL-A",
                [fan1, fan2, fan3],
                [controllerA, controllerB],
                [curve]));

        var reboundFan1 = Assert.Single(output.Fans, fan => fan.Id == "fan-1");
        var reboundFan2 = Assert.Single(output.Fans, fan => fan.Id == "fan-2");
        var reboundFan3 = Assert.Single(output.Fans, fan => fan.Id == "fan-3");

        Assert.Null(reboundFan1.FanController);
        Assert.Equal("control-a", reboundFan2.FanController?.Id);
        Assert.Equal("control-b", reboundFan3.FanController?.Id);

        Assert.NotNull(persister.PersistedSnapshot);
        Assert.Same(curve, Assert.Single(persister.PersistedSnapshot!.FanCurves));
        Assert.Equal(2, persister.PersistedSnapshot.FanControllerMappings.Count);
        Assert.Contains(persister.PersistedSnapshot.FanControllerMappings, mapping => mapping.fanId == "fan-2" && mapping.controllerId == "control-a");
        Assert.Contains(persister.PersistedSnapshot.FanControllerMappings, mapping => mapping.fanId == "fan-3" && mapping.controllerId == "control-b");
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenTargetFanIsMissing()
    {
        var controller = new FanController("control-a")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };

        var persister = new TestPersister();
        var useCase = new AttachFanControllerUseCase(persister);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => useCase.ExecuteAsync(new AttachFanControllerInput(
                "missing-fan",
                "control-a",
                [new FanDevice("fan-1")],
                [controller],
                [])));

        Assert.Contains("was not found", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(persister.PersistedSnapshot);
    }

    [Theory]
    [InlineData("", "control-a", "FanId")]
    [InlineData("fan-1", "", "ControllerId")]
    public async Task ExecuteAsync_ThrowsForWhitespaceIdentifiers(string fanId, string controllerId, string parameterName)
    {
        var controller = new FanController("control-a")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };

        var fan = new FanDevice("fan-1") { FanController = controller };

        var persister = new TestPersister();
        var useCase = new AttachFanControllerUseCase(persister);

        var exception = await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(new AttachFanControllerInput(
                fanId,
                controllerId,
                [fan],
                [controller],
                [])));

        Assert.Equal(parameterName, exception.ParamName);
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
