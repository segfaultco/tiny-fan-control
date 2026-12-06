using FanControl.App.UseCases;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.UseCases;

public sealed class AttachFanControllerUseCaseTests
{
    [Fact]
    public async Task ExecuteAsync_RebindsController()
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

        var useCase = new AttachFanControllerUseCase();

        var output = await useCase.ExecuteAsync(new AttachFanControllerInput(
                "FAN-2",
                "CONTROL-A",
                [fan1, fan2, fan3],
                [controllerA, controllerB]), TestContext.Current.CancellationToken);

        Assert.Same(fan2, output.Fan);
        Assert.Null(fan1.FanController);
        Assert.Same(controllerA, fan2.FanController);
        Assert.Same(controllerB, fan3.FanController);
        Assert.Null(output.ReplacedController);
    }

    [Fact]
    public async Task ExecuteAsync_ReportsTheControllerTheFanHadBefore()
    {
        var controllerA = new FanController("control-a");
        var controllerB = new FanController("control-b");
        var fan1 = new FanDevice("fan-1") { FanController = controllerA };
        var fan2 = new FanDevice("fan-2") { FanController = controllerB };

        var output = await new AttachFanControllerUseCase().ExecuteAsync(new AttachFanControllerInput(
                "fan-1",
                "control-b",
                [fan1, fan2],
                [controllerA, controllerB]), TestContext.Current.CancellationToken);

        Assert.Same(controllerA, output.ReplacedController);
        Assert.Same(controllerB, fan1.FanController);
        Assert.Null(fan2.FanController);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenTargetFanIsMissing()
    {
        var controller = new FanController("control-a")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };

        var useCase = new AttachFanControllerUseCase();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => useCase.ExecuteAsync(new AttachFanControllerInput(
                "missing-fan",
                "control-a",
                [new FanDevice("fan-1")],
                [controller]), TestContext.Current.CancellationToken));

        Assert.Contains("was not found", exception.Message, StringComparison.OrdinalIgnoreCase);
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

        var useCase = new AttachFanControllerUseCase();

        var exception = await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(new AttachFanControllerInput(
                fanId,
                controllerId,
                [fan],
                [controller]), TestContext.Current.CancellationToken));

        Assert.Equal(parameterName, exception.ParamName);
    }
}
