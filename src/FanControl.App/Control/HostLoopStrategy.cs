using FanControl.Core.Models;

namespace FanControl.App.Control;

/// <summary>
/// Writes the curve's target every tick it changes: as a duty cycle, or as a boost on top of the firmware's control.
/// A duty whose hardware reports what it runs is also written again when the hardware lost it; see
/// <see cref="DutyCheck"/>.
/// </summary>
internal sealed class HostLoopStrategy : IFanControlStrategy
{
    /// <summary>Smallest change of output worth a write, in percent.</summary>
    internal const float MinimumChangePercent = 0.2f;

    private readonly Func<float, float> snap;
    private readonly Func<float?> lastWritten;
    private readonly Func<float, CancellationToken, Task> write;
    private readonly DutyCheck? check;

    private HostLoopStrategy(
        FanController controller,
        Func<float, float> snap,
        Func<float?> lastWritten,
        Func<float, CancellationToken, Task> write,
        DutyCheck? check = null)
    {
        Controller = controller;
        this.snap = snap;
        this.lastWritten = lastWritten;
        this.write = write;
        this.check = check;
    }

    public FanController Controller { get; }

    public bool NeedsReadBack => check?.IsDue ?? false;

    /// <param name="duty">The fan's controller; it is checked when its hardware reports the duty it runs.</param>
    /// <param name="time">The clock the checks are timed by.</param>
    public static HostLoopStrategy For(DutyController duty, TimeProvider time) =>
        new(duty, duty.Snap, () => duty.Duty, duty.SetDutyAsync, duty.ReadBackHandler is null ? null : new DutyCheck(duty, time));

    /// <summary>The curve's output is the boost: 0 % leaves the firmware's own speed.</summary>
    public static HostLoopStrategy For(BoostController boost) =>
        new(boost, boost.Snap, () => boost.Boost, boost.SetBoostAsync);

    /// <exception cref="InvalidOperationException">
    /// Thrown when the fan doesn't run the duty written to it, so that the app hands it back to its firmware.
    /// </exception>
    public async ValueTask ApplyAsync(float targetPercentage, CancellationToken cancellationToken)
    {
        check?.ThrowIfGivenUp();

        var output = snap(targetPercentage);
        var writeAgain = check is not null && await check.MustWriteAsync(cancellationToken).ConfigureAwait(false);

        // A controller only remembers an output while it is acquired.
        var current = lastWritten();
        if (!writeAgain && current is { } written && MathF.Abs(output - written) < MinimumChangePercent)
            return;

        await Controller.AcquireAsync(cancellationToken).ConfigureAwait(false);
        await write(output, cancellationToken).ConfigureAwait(false);

        if (current is null)
            check?.TakenOver();
    }
}
