using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.App.Tests;

public sealed class SaveFanCurveTests
{
    private static FanDevice ControllableFan(string id) => new(id)
    {
        Name = id,
        FanController = new DutyController($"control-{id}") { SetDutyHandler = (_, _) => Task.CompletedTask }
    };

    [Fact]
    public void CreateCurve_CreatesNamedCurveForSeveralFans()
    {
        var fan1 = ControllableFan("fan-1");
        var fan2 = ControllableFan("fan-2");
        var sensor = new TemperatureSensor("sensor-1");

        var curve = new FanCurveDefinition(null, "  Case fans ", "sensor-1", ["fan-1", "fan-2"], [(30f, 25), (60f, 90)], 1.5f, 1500)
            .CreateCurve([fan1, fan2], [sensor]);

        Assert.Equal("Case fans", curve.Name);
        Assert.Equal(["fan-1", "fan-2"], curve.Fans.Select(fan => fan.Id));
        Assert.Equal(1.5f, curve.TemperatureHysteresisC);
        Assert.Same(curve, Assert.Single(TinyFanControlApp.Put([], curve)));
    }

    [Theory]
    [InlineData(" Case fan ", "Case fan")]
    [InlineData("", "fan-1")]
    [InlineData("A fan with a name that is a good deal longer than what a curve's may be", "A fan with a name that is a good deal longer than what a curve's")]
    public void CreateCurve_NamesACurveWithoutANameAfterItsFirstFan(string fanName, string curveName)
    {
        var fan1 = new FanDevice("fan-1") { Name = fanName, FanController = ControllableFan("fan-1").FanController };

        var curve = new FanCurveDefinition(null, " ", "sensor-1", ["fan-1", "fan-2"], [(20f, 30)])
            .CreateCurve([fan1, ControllableFan("fan-2")], [new TemperatureSensor("sensor-1")]);

        Assert.Equal(curveName, curve.Name);
    }

    [Fact]
    public void Put_ReplacesCurveWithSameIdInPlace()
    {
        var fan1 = ControllableFan("fan-1");
        var fan2 = ControllableFan("fan-2");
        var sensor1 = new TemperatureSensor("sensor-1");
        var sensor2 = new TemperatureSensor("sensor-2");

        var first = new FanCurve("First", sensor1, [fan1], [(20f, 30)]);
        var second = new FanCurve("Second", sensor2, [fan2], [(20f, 30)]);

        var saved = new FanCurveDefinition(first.Id, "Renamed", "sensor-2", ["fan-1"], [(25f, 40), (70f, 100)])
            .CreateCurve([fan1, fan2], [sensor1, sensor2]);
        var curves = TinyFanControlApp.Put([first, second], saved);

        Assert.Equal(first.Id, saved.Id);
        Assert.Collection(
            curves,
            curve =>
            {
                Assert.Equal(first.Id, curve.Id);
                Assert.Equal("Renamed", curve.Name);
                Assert.Equal("sensor-2", curve.Sensor.Id);
            },
            curve => Assert.Same(second, curve));
    }

    [Fact]
    public void Put_RefusesANewCurvePastTheLimitButStillReplacesOne()
    {
        var sensor = new TemperatureSensor("sensor-1");
        FanCurve[] full = [.. Enumerable.Range(0, 64).Select(i => new FanCurve($"Curve {i}", sensor, [], [(20f, 30)]))];
        var replacement = new FanCurve("Replacement", sensor, [], [(20f, 30)], id: full[0].Id);

        Assert.Same(replacement, TinyFanControlApp.Put(full, replacement)[0]);
        Assert.Equal(64, TinyFanControlApp.Put(full[1..], full[0]).Length);
        var exception = Assert.Throws<InvalidOperationException>(() => TinyFanControlApp.Put(full, new FanCurve("One more", sensor, [], [(20f, 30)])));
        Assert.Contains("at most 64", exception.Message);
    }

    [Fact]
    public void Put_MovesFansOutOfOtherCurves()
    {
        var fan1 = ControllableFan("fan-1");
        var fan2 = ControllableFan("fan-2");
        var fan3 = ControllableFan("fan-3");
        var sensor = new TemperatureSensor("sensor-1");
        var shared = new FanCurve("Shared", sensor, [fan1, fan2], [(20f, 30)]);
        var single = new FanCurve("Single", sensor, [fan3], [(20f, 30)]);

        var saved = new FanCurveDefinition(null, "New", "sensor-1", ["fan-2", "fan-3"], [(20f, 50)])
            .CreateCurve([fan1, fan2, fan3], [sensor]);
        var curves = TinyFanControlApp.Put([shared, single], saved);

        // A curve that lost its only fan stays, with none.
        Assert.Collection(
            curves,
            curve => Assert.Equal((shared.Id, "Shared", "fan-1"), (curve.Id, curve.Name, Assert.Single(curve.Fans).Id)),
            curve => Assert.Equal((single.Id, "Single", 0), (curve.Id, curve.Name, curve.Fans.Count)),
            curve => Assert.Same(saved, curve));
        Assert.Equal(["fan-2", "fan-3"], saved.Fans.Select(fan => fan.Id));
    }

    [Fact]
    public void CreateCurve_ThrowsWhenFanIsNotControllable()
    {
        var fan = new FanDevice("fan-1") { FanController = null };
        var sensor = new TemperatureSensor("sensor-1");

        var exception = Assert.Throws<InvalidOperationException>(() => new FanCurveDefinition(null, "Curve", "sensor-1", ["fan-1"], [(20f, 30), (50f, 70)])
            .CreateCurve([fan], [sensor]));

        Assert.Contains("not controllable", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreateCurve_ThrowsWhenSensorIsMissing()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new FanCurveDefinition(null, "Curve", "sensor-missing", ["fan-1"], [(20f, 30), (50f, 70)])
            .CreateCurve([ControllableFan("fan-1")], [new TemperatureSensor("sensor-1")]));

        Assert.Contains("was not found", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreateCurve_ThrowsWhenThereIsNothingToNameTheCurveAfter()
    {
        Assert.Throws<ArgumentException>(() => new FanCurveDefinition(null, "  ", "sensor-1", [], [(20f, 30)])
            .CreateCurve([], [new TemperatureSensor("sensor-1")]));
    }
}
