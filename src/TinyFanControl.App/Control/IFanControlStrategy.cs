using TinyFanControl.Core.Models;

namespace TinyFanControl.App.Control;

/// <summary>
/// How one fan follows its curve. <see cref="ControlPlanner"/> picks one from what drives the fan.
/// </summary>
internal interface IFanControlStrategy
{
    /// <summary>Smallest change of output worth a write, in percent.</summary>
    const float MinimumChangePercent = 0.2f;

    /// <summary>Gets the controller the strategy writes to.</summary>
    FanController Controller { get; }

    /// <summary>
    /// Gets whether the strategy needs its controller's output read on this tick, to check the fan runs what was
    /// written. The tick then reads the controller's device as well as the curve's sensor. Only a strategy that checks
    /// on a tick says so.
    /// </summary>
    bool NeedsReadBack => false;

    /// <summary>
    /// Gets how long the fan goes without a tick: not at all when it follows the curve's target, which every probe may
    /// change. Only for a strategy whose fan runs the curve by itself, so that a sensor isn't read for nothing.
    /// </summary>
    TimeSpan TimeUntilDue => TimeSpan.Zero;

    /// <summary>
    /// Drives the fan toward the curve's target, taking it from its firmware first when needed. Writes only what
    /// would change the fan, or what its hardware lost.
    /// </summary>
    /// <param name="targetPercentage">What the curve gives at its last reading, in percent.</param>
    /// <param name="cancellationToken">A token used to cancel the writes.</param>
    ValueTask ApplyAsync(float targetPercentage, CancellationToken cancellationToken);
}
