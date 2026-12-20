using TinyFanControl.App.UseCases;
using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.App.Tests.UseCases;

public sealed class SaveFanCurveUseCaseTests
{
    private static FanDevice ControllableFan(string id) => new(id)
    {
        Name = id,
        FanController = new DutyController($"control-{id}") { SetDutyHandler = (_, _) => Task.CompletedTask }
    };

    [Fact]
    public void Execute_CreatesNamedCurveForSeveralFans()
    {
        var fan1 = ControllableFan("fan-1");
        var fan2 = ControllableFan("fan-2");
        var sensor = new TemperatureSensor("sensor-1");

        var output = SaveFanCurveUseCase.Execute(new SaveFanCurveInput(
            new FanCurveDefinition(null, "  Case fans ", "sensor-1", ["fan-1", "fan-2"], [(30f, 25), (60f, 90)], 1.5f, 1500),
            [fan1, fan2],
            [sensor],
            []));

        Assert.Equal("Case fans", output.FanCurve.Name);
        Assert.Equal(["fan-1", "fan-2"], output.FanCurve.Fans.Select(fan => fan.Id));
        Assert.Equal(1.5f, output.FanCurve.TemperatureHysteresisC);
        Assert.Same(output.FanCurve, Assert.Single(output.FanCurves));
    }

    [Theory]
    [InlineData(" Case fan ", "Case fan")]
    [InlineData("", "fan-1")]
    [InlineData("A fan with a name that is a good deal longer than what a curve's may be", "A fan with a name that is a good deal longer than what a curve's")]
    public void Execute_NamesACurveWithoutANameAfterItsFirstFan(string fanName, string curveName)
    {
        var fan1 = new FanDevice("fan-1") { Name = fanName, FanController = ControllableFan("fan-1").FanController };

        var output = SaveFanCurveUseCase.Execute(new SaveFanCurveInput(
            new FanCurveDefinition(null, " ", "sensor-1", ["fan-1", "fan-2"], [(20f, 30)]),
            [fan1, ControllableFan("fan-2")],
            [new TemperatureSensor("sensor-1")],
            []));

        Assert.Equal(curveName, output.FanCurve.Name);
    }

    [Fact]
    public void Execute_ReplacesCurveWithSameIdInPlace()
    {
        var fan1 = ControllableFan("fan-1");
        var fan2 = ControllableFan("fan-2");
        var sensor1 = new TemperatureSensor("sensor-1");
        var sensor2 = new TemperatureSensor("sensor-2");

        var first = new FanCurve("First", sensor1, [fan1], [(20f, 30)]);
        var second = new FanCurve("Second", sensor2, [fan2], [(20f, 30)]);

        var output = SaveFanCurveUseCase.Execute(new SaveFanCurveInput(
            new FanCurveDefinition(first.Id, "Renamed", "sensor-2", ["fan-1"], [(25f, 40), (70f, 100)]),
            [fan1, fan2],
            [sensor1, sensor2],
            [first, second]));

        Assert.Equal(first.Id, output.FanCurve.Id);
        Assert.Collection(
            output.FanCurves,
            curve =>
            {
                Assert.Equal(first.Id, curve.Id);
                Assert.Equal("Renamed", curve.Name);
                Assert.Equal("sensor-2", curve.Sensor.Id);
            },
            curve => Assert.Same(second, curve));
    }

    [Fact]
    public void Execute_MovesFansOutOfOtherCurves()
    {
        var fan1 = ControllableFan("fan-1");
        var fan2 = ControllableFan("fan-2");
        var sensor = new TemperatureSensor("sensor-1");
        var existing = new FanCurve("Existing", sensor, [fan1, fan2], [(20f, 30)]);

        var output = SaveFanCurveUseCase.Execute(new SaveFanCurveInput(
            new FanCurveDefinition(null, "New", "sensor-1", ["fan-2"], [(20f, 50)]),
            [fan1, fan2],
            [sensor],
            [existing]));

        Assert.Equal(2, output.FanCurves.Count);
        var remaining = Assert.Single(output.FanCurves, curve => curve.Id == existing.Id);
        Assert.Equal("fan-1", Assert.Single(remaining.Fans).Id);
        Assert.Equal("Existing", remaining.Name);
        Assert.Equal("fan-2", Assert.Single(output.FanCurve.Fans).Id);
    }

    [Fact]
    public void Execute_ThrowsWhenFanIsNotControllable()
    {
        var fan = new FanDevice("fan-1") { FanController = null };
        var sensor = new TemperatureSensor("sensor-1");

        var exception = Assert.Throws<InvalidOperationException>(() => SaveFanCurveUseCase.Execute(new SaveFanCurveInput(
            new FanCurveDefinition(null, "Curve", "sensor-1", ["fan-1"], [(20f, 30), (50f, 70)]),
            [fan],
            [sensor],
            [])));

        Assert.Contains("not controllable", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Execute_ThrowsWhenSensorIsMissing()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => SaveFanCurveUseCase.Execute(new SaveFanCurveInput(
            new FanCurveDefinition(null, "Curve", "sensor-missing", ["fan-1"], [(20f, 30), (50f, 70)]),
            [ControllableFan("fan-1")],
            [new TemperatureSensor("sensor-1")],
            [])));

        Assert.Contains("was not found", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Execute_ThrowsWhenThereIsNothingToNameTheCurveAfter()
    {
        Assert.Throws<ArgumentException>(() => SaveFanCurveUseCase.Execute(new SaveFanCurveInput(
            new FanCurveDefinition(null, "  ", "sensor-1", [], [(20f, 30)]),
            [],
            [new TemperatureSensor("sensor-1")],
            [])));
    }
}
