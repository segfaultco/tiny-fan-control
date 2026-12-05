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

        var reboundFan1 = Assert.Single(output.Fans, fan => fan.Id == "fan-1");
        var reboundFan2 = Assert.Single(output.Fans, fan => fan.Id == "fan-2");
        var reboundFan3 = Assert.Single(output.Fans, fan => fan.Id == "fan-3");

        Assert.Null(reboundFan1.FanController);
        Assert.Equal("control-a", reboundFan2.FanController?.Id);
        Assert.Equal("control-b", reboundFan3.FanController?.Id);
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
