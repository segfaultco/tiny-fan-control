using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.App.Control;
using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.App.Tests.Control;

public sealed class ControlPlannerTests
{
    private static readonly FirmwareCurveShape Shape = new([40f, 50f, 60f, 70f, 80f]);
    private static readonly FanLevel[] Levels = [new("Off", 0), new("Low", 40), new("High", 100)];

    private static FanDevice Fan(string id, FanController? controller) => new(id) { FanController = controller };

    private static FanCurve Curve(string name, TemperatureSensor sensor, params FanDevice[] fans) =>
        new(name, sensor, fans, [(40f, 20), (80f, 100)]);

    [Fact]
    public void Plan_PicksAStrategyByControllerKind()
    {
        var duty = new DutyController("duty");
        var boost = new BoostController("boost", 100);
        var level = new LevelController("level", Levels);
        var firmware = new FirmwareCurveController("firmware", Shape);
        var fans = new[]
        {
            Fan("fan-duty", duty),
            Fan("fan-boost", boost),
            Fan("fan-level", level),
            Fan("fan-firmware", firmware),
        };

        var plan = new ControlPlanner(TimeProvider.System, NullLogger.Instance).Plan(
            [Curve("curve", new TemperatureSensor("sensor"), fans)],
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        Assert.Collection(
            Assert.Single(plan).Strategies,
            strategy =>
            {
                Assert.IsType<DutyStrategy>(strategy);
                Assert.Same(duty, strategy.Controller);
            },
            strategy =>
            {
                Assert.IsType<BoostStrategy>(strategy);
                Assert.Same(boost, strategy.Controller);
            },
            strategy =>
            {
                Assert.IsType<QuantizedStrategy>(strategy);
                Assert.Same(level, strategy.Controller);
            },
            strategy =>
            {
                Assert.IsType<FirmwareCurveStrategy>(strategy);
                Assert.Same(firmware, strategy.Controller);
            });
    }

    [Fact]
    public void Plan_LeavesOutFansInAutoMode()
    {
        var auto = new DutyController("auto");
        var driven = new DutyController("driven");
        var curve = Curve("curve", new TemperatureSensor("sensor"), Fan("FAN-1", auto), Fan("fan-2", driven));

        var plan = new ControlPlanner(TimeProvider.System, NullLogger.Instance).Plan(
            [curve],
            new HashSet<string>(["fan-1"], StringComparer.OrdinalIgnoreCase));

        Assert.Same(driven, Assert.Single(Assert.Single(plan).Strategies).Controller);
    }

    [Fact]
    public void Plan_LeavesOutFansWithoutAController()
    {
        var curve = Curve("curve", new TemperatureSensor("sensor"), Fan("fan-1", null));

        var plan = new ControlPlanner(TimeProvider.System, NullLogger.Instance).Plan(
            [curve],
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        Assert.Empty(Assert.Single(plan).Strategies);
    }

    [Fact]
    public void Plan_ResamplesTheCurveForFirmwareFans()
    {
        var firmware = new FirmwareCurveController("firmware", Shape);
        var curve = Curve("curve", new TemperatureSensor("sensor"), Fan("fan-1", firmware));

        var plan = new ControlPlanner(TimeProvider.System, NullLogger.Instance).Plan(
            [curve],
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        var strategy = Assert.IsType<FirmwareCurveStrategy>(Assert.Single(Assert.Single(plan).Strategies));
        Assert.Equal(Shape.Resample(curve), strategy.Table);
    }

    [Fact]
    public void Plan_KeepsTheCurveOrder()
    {
        var first = Curve("first", new TemperatureSensor("sensor-1"), Fan("fan-1", new DutyController("duty-1")));
        var second = Curve("second", new TemperatureSensor("sensor-2"), Fan("fan-2", new DutyController("duty-2")));

        var plans = new ControlPlanner(TimeProvider.System, NullLogger.Instance).Plan(
            [first, second],
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        Assert.Collection(
            plans,
            plan => Assert.Same(first, plan.Curve),
            plan => Assert.Same(second, plan.Curve));
    }
}
