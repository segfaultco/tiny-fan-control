using FanControl.App.UseCases;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.UseCases;

public sealed class AttachFanControllerUseCaseTests
{
    [Fact]
    public void Execute_RebindsController()
    {
        var controllerA = new DutyController("control-a")
        {
            SetDutyHandler = (_, _) => Task.CompletedTask
        };
        var controllerB = new DutyController("control-b")
        {
            SetDutyHandler = (_, _) => Task.CompletedTask
        };

        var fan1 = new FanDevice("fan-1") { FanController = controllerA };
        var fan2 = new FanDevice("fan-2") { FanController = null };
        var fan3 = new FanDevice("fan-3") { FanController = controllerB };

        AttachFanControllerUseCase.Execute(new AttachFanControllerInput(
                "FAN-2",
                "CONTROL-A",
                [fan1, fan2, fan3],
                [controllerA, controllerB]));

        Assert.Null(fan1.FanController);
        Assert.Same(controllerA, fan2.FanController);
        Assert.Same(controllerB, fan3.FanController);
    }

    [Fact]
    public void Execute_ReplacesTheFansController()
    {
        var controllerA = new DutyController("control-a");
        var controllerB = new DutyController("control-b");
        var fan1 = new FanDevice("fan-1") { FanController = controllerA };
        var fan2 = new FanDevice("fan-2") { FanController = controllerB };

        AttachFanControllerUseCase.Execute(new AttachFanControllerInput(
                "fan-1",
                "control-b",
                [fan1, fan2],
                [controllerA, controllerB]));

        Assert.Same(controllerB, fan1.FanController);
        Assert.Null(fan2.FanController);
    }

    [Fact]
    public void Execute_ThrowsWhenTargetFanIsMissing()
    {
        var controller = new DutyController("control-a")
        {
            SetDutyHandler = (_, _) => Task.CompletedTask
        };

        var exception = Assert.Throws<InvalidOperationException>(() => AttachFanControllerUseCase.Execute(new AttachFanControllerInput(
                "missing-fan",
                "control-a",
                [new FanDevice("fan-1")],
                [controller])));

        Assert.Contains("was not found", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("", "control-a", "FanId")]
    [InlineData("fan-1", "", "ControllerId")]
    public void Execute_ThrowsForWhitespaceIdentifiers(string fanId, string controllerId, string parameterName)
    {
        var controller = new DutyController("control-a")
        {
            SetDutyHandler = (_, _) => Task.CompletedTask
        };

        var fan = new FanDevice("fan-1") { FanController = controller };

        var exception = Assert.Throws<ArgumentException>(() => AttachFanControllerUseCase.Execute(new AttachFanControllerInput(
                fanId,
                controllerId,
                [fan],
                [controller])));

        Assert.Equal(parameterName, exception.ParamName);
    }
}
