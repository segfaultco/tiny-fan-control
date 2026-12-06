using FanControl.Core.Models;

namespace FanControl.App.Control;

/// <summary>
/// How one fan follows its curve. <see cref="ControlPlanner"/> picks one from what drives the fan.
/// </summary>
internal interface IFanControlStrategy
{
    /// <summary>Gets the controller the strategy writes to.</summary>
    FanController Controller { get; }

    /// <summary>
    /// Drives the fan toward the curve's target, taking it from its firmware first when needed. Writes only what
    /// would change the fan.
    /// </summary>
    /// <param name="targetPercentage">What the curve gives at its last reading, in percent.</param>
    /// <param name="cancellationToken">A token used to cancel the writes.</param>
    ValueTask ApplyAsync(float targetPercentage, CancellationToken cancellationToken);
}
