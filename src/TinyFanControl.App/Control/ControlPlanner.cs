using System.Diagnostics;
using Microsoft.Extensions.Logging;
using TinyFanControl.Core.Models;

namespace TinyFanControl.App.Control;

/// <summary>A curve and how it reaches each fan it drives.</summary>
internal sealed record CurvePlan(FanCurve Curve, IFanControlStrategy[] Strategies)
{
    /// <summary>Gets what drives the curve's fans.</summary>
    public IEnumerable<FanController> Controllers => Strategies.Select(strategy => strategy.Controller);

    /// <summary>
    /// Gets whether the curve is still at work: it has a target, or one of its fans is acquired, as after an edit. Neither
    /// once its fans were handed back and it was reset.
    /// </summary>
    public bool IsActive => Curve.TargetPercentage is not null || Array.Exists(Strategies, strategy => strategy.Controller.IsAcquired);

    /// <summary>
    /// Gets how long until the curve has to run: until its next probe, or longer while its fans' firmware runs it. A curve
    /// that drives no fan never has to.
    /// </summary>
    public TimeSpan TimeUntilDue
    {
        get
        {
            var fans = TimeUntilAFanIsDue;
            var probe = Curve.TimeUntilNextProbe;
            return fans > probe ? fans : probe;
        }
    }

    /// <summary>Gets whether the curve has to run now. Like its probe, it is due a little early, because timers fire early.</summary>
    public bool IsDue => Curve.IsProbeDue && TimeUntilAFanIsDue == TimeSpan.Zero;

    private TimeSpan TimeUntilAFanIsDue
    {
        get
        {
            var earliest = TimeSpan.MaxValue;
            foreach (var strategy in Strategies)
            {
                if (strategy.TimeUntilDue is var due && due < earliest)
                    earliest = due;
            }

            return earliest;
        }
    }

    /// <summary>Reads the curve's target and drives its fans toward it.</summary>
    public async ValueTask ApplyAsync(CancellationToken cancellationToken, bool refreshSensor = true)
    {
        await Curve.UpdateTargetAsync(refreshSensor, cancellationToken).ConfigureAwait(false);
        if (Curve.TargetPercentage is not { } target)
            return;

        foreach (var strategy in Strategies)
        {
            await strategy.ApplyAsync(target, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Turns what the user asked for (curves, and the fans left to their firmware) into what the tick runs: for every
/// curve, a strategy per fan, chosen by what drives the fan.
/// </summary>
/// <remarks>The plan is made again whenever a curve or a fan mode changes; the tick only runs it.</remarks>
internal sealed class ControlPlanner(TimeProvider time, ILogger logger)
{
    /// <param name="curves">The curves, in order.</param>
    /// <param name="autoFanIds">The fans the user left to their firmware, even if a curve lists them.</param>
    /// <param name="except">A controller no curve may drive for now, if any.</param>
    public CurvePlan[] Plan(IEnumerable<FanCurve> curves, IReadOnlySet<string> autoFanIds, FanController? except = null) =>
        curves
            .Select(curve => new CurvePlan(
                curve,
                curve.Fans
                    .Where(fan => !autoFanIds.Contains(fan.Id))
                    .Select(fan => fan.FanController)
                    .OfType<FanController>()
                    .Where(controller => controller != except)
                    .Select(controller => StrategyFor(controller, curve))
                    .ToArray()))
            .ToArray();

    private IFanControlStrategy StrategyFor(FanController controller, FanCurve curve) => controller switch
    {
        DutyController duty => new DutyStrategy(duty, time, logger),
        BoostController boost => new BoostStrategy(boost),
        LevelController levels => new QuantizedStrategy(levels, time),
        FirmwareCurveController firmware => new FirmwareCurveStrategy(firmware, firmware.Shape.Resample(curve), time),
        _ => throw new UnreachableException($"Unknown fan controller kind '{controller.GetType().Name}'."),
    };
}
