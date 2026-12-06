using FanControl.Core.Models;

namespace FanControl.App.Control;

/// <summary>
/// Writes the curve's target every tick it changes: as a duty cycle, or as a boost on top of the firmware's control.
/// </summary>
internal sealed class HostLoopStrategy : IFanControlStrategy
{
    /// <summary>Smallest change of output worth a write, in percent.</summary>
    internal const float MinimumChangePercent = 0.2f;

    private readonly Func<float, float> snap;
    private readonly Func<float?> lastWritten;
    private readonly Func<float, CancellationToken, Task> write;

    private HostLoopStrategy(
        FanController controller,
        Func<float, float> snap,
        Func<float?> lastWritten,
        Func<float, CancellationToken, Task> write)
    {
        Controller = controller;
        this.snap = snap;
        this.lastWritten = lastWritten;
        this.write = write;
    }

    public FanController Controller { get; }

    public static HostLoopStrategy For(DutyController duty) =>
        new(duty, duty.Snap, () => duty.Duty, duty.SetDutyAsync);

    /// <summary>The curve's output is the boost: 0 % leaves the firmware's own speed.</summary>
    public static HostLoopStrategy For(BoostController boost) =>
        new(boost, boost.Snap, () => boost.Boost, boost.SetBoostAsync);

    public async ValueTask ApplyAsync(float targetPercentage, CancellationToken cancellationToken)
    {
        var output = snap(targetPercentage);

        // A controller only remembers an output while it is acquired.
        if (lastWritten() is { } current && MathF.Abs(output - current) < MinimumChangePercent)
            return;

        await Controller.AcquireAsync(cancellationToken).ConfigureAwait(false);
        await write(output, cancellationToken).ConfigureAwait(false);
    }
}
