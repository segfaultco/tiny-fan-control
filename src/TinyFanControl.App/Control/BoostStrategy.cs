using TinyFanControl.Core.Models;

namespace TinyFanControl.App.Control;

/// <summary>
/// Writes the curve's target every tick it changes, as a boost on top of the firmware's control: 0 % leaves the
/// firmware's own speed.
/// </summary>
internal sealed class BoostStrategy(BoostController controller) : IFanControlStrategy
{
    public FanController Controller => controller;

    public async ValueTask ApplyAsync(float targetPercentage, CancellationToken cancellationToken)
    {
        var output = controller.Snap(targetPercentage);

        // A controller only remembers a boost while it is acquired.
        if (controller.Boost is { } current && MathF.Abs(output - current) < IFanControlStrategy.MinimumChangePercent)
            return;

        await controller.AcquireAsync(cancellationToken).ConfigureAwait(false);
        await controller.SetBoostAsync(output, cancellationToken).ConfigureAwait(false);
    }
}
