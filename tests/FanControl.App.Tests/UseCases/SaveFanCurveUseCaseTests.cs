using FanControl.App.Abstractions;
using FanControl.App.UseCases;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.UseCases;

public sealed class SaveFanCurveUseCaseTests
{
    private static FanDevice ControllableFan(string id) => new(id)
    {
        Name = id,
        FanController = new FanController($"control-{id}") { UpdateSpeedHandler = (_, _) => Task.CompletedTask }
    };

    [Fact]
    public async Task ExecuteAsync_CreatesNamedCurveForSeveralFans()
    {
        var fan1 = ControllableFan("fan-1");
        var fan2 = ControllableFan("fan-2");
        var sensor = new TemperatureSensor("sensor-1");

        var output = await new SaveFanCurveUseCase().ExecuteAsync(new SaveFanCurveInput(
            new FanCurveDefinition(null, "  Case fans ", "sensor-1", ["fan-1", "fan-2"], [(30f, 25), (60f, 90)], 1.5f, 1000),
            [fan1, fan2],
            [sensor],
            []), TestContext.Current.CancellationToken);

        Assert.Equal("Case fans", output.FanCurve.Name);
        Assert.Equal(["fan-1", "fan-2"], output.FanCurve.Fans.Select(fan => fan.Id));
        Assert.Equal(1.5f, output.FanCurve.TemperatureHysteresisC);
        Assert.Same(output.FanCurve, Assert.Single(output.FanCurves));
    }

    [Fact]
    public async Task ExecuteAsync_ReplacesCurveWithSameIdInPlace()
    {
        var fan1 = ControllableFan("fan-1");
        var fan2 = ControllableFan("fan-2");
        var sensor1 = new TemperatureSensor("sensor-1");
        var sensor2 = new TemperatureSensor("sensor-2");

        var first = new FanCurve("First", sensor1, [fan1], [(20f, 30)]);
        var second = new FanCurve("Second", sensor2, [fan2], [(20f, 30)]);

        var output = await new SaveFanCurveUseCase().ExecuteAsync(new SaveFanCurveInput(
            new FanCurveDefinition(first.Id, "Renamed", "sensor-2", ["fan-1"], [(25f, 40), (70f, 100)]),
            [fan1, fan2],
            [sensor1, sensor2],
            [first, second]), TestContext.Current.CancellationToken);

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
    public async Task ExecuteAsync_MovesFansOutOfOtherCurves()
    {
        var fan1 = ControllableFan("fan-1");
        var fan2 = ControllableFan("fan-2");
        var sensor = new TemperatureSensor("sensor-1");
        var existing = new FanCurve("Existing", sensor, [fan1, fan2], [(20f, 30)]);

        var output = await new SaveFanCurveUseCase().ExecuteAsync(new SaveFanCurveInput(
            new FanCurveDefinition(null, "New", "sensor-1", ["fan-2"], [(20f, 50)]),
            [fan1, fan2],
            [sensor],
            [existing]), TestContext.Current.CancellationToken);

        Assert.Equal(2, output.FanCurves.Count);
        var remaining = Assert.Single(output.FanCurves, curve => curve.Id == existing.Id);
        Assert.Equal("fan-1", Assert.Single(remaining.Fans).Id);
        Assert.Equal("Existing", remaining.Name);
        Assert.Equal("fan-2", Assert.Single(output.FanCurve.Fans).Id);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenFanIsNotControllable()
    {
        var fan = new FanDevice("fan-1") { FanController = null };
        var sensor = new TemperatureSensor("sensor-1");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => new SaveFanCurveUseCase().ExecuteAsync(new SaveFanCurveInput(
            new FanCurveDefinition(null, "Curve", "sensor-1", ["fan-1"], [(20f, 30), (50f, 70)]),
            [fan],
            [sensor],
            []), TestContext.Current.CancellationToken));

        Assert.Contains("not controllable", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenSensorIsMissing()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => new SaveFanCurveUseCase().ExecuteAsync(new SaveFanCurveInput(
            new FanCurveDefinition(null, "Curve", "sensor-missing", ["fan-1"], [(20f, 30), (50f, 70)]),
            [ControllableFan("fan-1")],
            [new TemperatureSensor("sensor-1")],
            []), TestContext.Current.CancellationToken));

        Assert.Contains("was not found", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenNameIsBlank()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => new SaveFanCurveUseCase().ExecuteAsync(new SaveFanCurveInput(
            new FanCurveDefinition(null, "  ", "sensor-1", ["fan-1"], [(20f, 30)]),
            [ControllableFan("fan-1")],
            [new TemperatureSensor("sensor-1")],
            []), TestContext.Current.CancellationToken));
    }
}
