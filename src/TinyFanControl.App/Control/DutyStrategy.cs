using Microsoft.Extensions.Logging;
using TinyFanControl.Core.Diagnostics;
using TinyFanControl.Core.Models;

namespace TinyFanControl.App.Control;

/// <summary>
/// Writes the curve's target as a duty cycle every tick it changes, and again when the fan's hardware reports that it
/// lost one.
/// </summary>
/// <remarks>
/// <para>
/// What was written is only what was asked. LibreHardwareMonitor drops a write when another program holds the chip's
/// bus, and says nothing; another fan tool can overwrite one. Where the hardware reports the duty it runs, a write that
/// would change nothing is therefore skipped only while the hardware agrees.
/// </para>
/// <para>
/// A reading is free when the tick reads the fan's chip anyway, for a curve that follows one of its sensors: every
/// such tick checks. Otherwise it costs a read of the chip, so a check is due on the tick after the fan is taken over,
/// on the tick after it was written again, and <see cref="CheckInterval"/> after the last check that found nothing
/// pressing. A changed target isn't checked at once: losing it leaves the fan at the previous target, which the next
/// check sets right.
/// </para>
/// <para>
/// "The next tick" is never sooner than <see cref="SettleTime"/>: hardware takes a moment to report a new duty, and a
/// curve may tick every second.
/// </para>
/// <para>
/// A fan whose reading moves toward the duty written is ramping, and is left to get there. One that runs another duty
/// lost a write: it is written again and checked on the next tick. When that check still finds another duty, the fan
/// is degraded (<see cref="DutyController.RunningDuty"/>): it is still written again at every interval, and clients
/// show it so that the user can act. It stops being degraded at the first check that finds it running its duty. Both
/// changes are logged, once each.
/// </para>
/// </remarks>
internal sealed class DutyStrategy(DutyController controller, TimeProvider time, ILogger logger) : IFanControlStrategy
{
    /// <summary>
    /// How far a reported duty may be from the one written, in percent. LibreHardwareMonitor truncates a duty to a
    /// chip's 1/255 steps or a GPU's whole percent, and some chips report whole percent.
    /// </summary>
    internal const float Tolerance = 1f;

    /// <summary>The longest a fan goes without a check when a check costs a read of its chip.</summary>
    internal static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long after a write, or after the last reading it judged, a reading tells something: shorter than the default
    /// tick, so that at that pace every reading counts.
    /// </summary>
    internal static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(1.5);

    /// <summary>When the duty was last written, or a reading last judged; a new plan waits too, as the old one may just have written.</summary>
    private long settlingSince = time.GetTimestamp();

    /// <summary>When the last check found nothing pressing, or <see langword="null"/> when the next tick checks.</summary>
    private long? checkedTimestamp;

    /// <summary>What the hardware last reported, to tell a fan that ramps from one that is stuck.</summary>
    private float? lastReported;

    /// <summary>Whether the last check wrote the duty again: one more check that disagrees finds the fan degraded.</summary>
    private bool rewritten;

    public FanController Controller => controller;

    /// <remarks>Never for hardware that can't report its duty, nor for a fan under its firmware.</remarks>
    public bool NeedsReadBack =>
        controller.ReadBackHandler is not null &&
        controller.Duty is not null &&
        HasSettled &&
        (checkedTimestamp is not { } since || time.GetElapsedTime(since) >= CheckInterval);

    private bool HasSettled => time.GetElapsedTime(settlingSince) >= SettleTime;

    public async ValueTask ApplyAsync(float targetPercentage, CancellationToken cancellationToken)
    {
        var output = controller.Snap(targetPercentage);
        var reading = await controller.ReadBackAsync(cancellationToken).ConfigureAwait(false);

        // A controller only remembers a duty while it is acquired.
        if (controller.Duty is not { } written)
        {
            // Taking over: the next tick checks the first duty. The reading tells a ramp from then on.
            lastReported = reading ?? lastReported;
            rewritten = false;
            checkedTimestamp = null;
        }
        else if (!WasLost(reading, written) && MathF.Abs(output - written) < IFanControlStrategy.MinimumChangePercent)
        {
            return;
        }

        await controller.AcquireAsync(cancellationToken).ConfigureAwait(false);
        await controller.SetDutyAsync(output, cancellationToken).ConfigureAwait(false);
        settlingSince = time.GetTimestamp();
    }

    /// <summary>
    /// Compares the duty the hardware reported at this tick's update, if that update read one, with the duty written:
    /// marks the fan degraded or not, and schedules the next check.
    /// </summary>
    /// <returns>Whether the hardware lost the duty, so that it is written again.</returns>
    private bool WasLost(float? reading, float written)
    {
        if (reading is not { } reported || !HasSettled)
            return false;

        settlingSince = time.GetTimestamp();
        var gap = MathF.Abs(reported - written);
        var ramping = lastReported is { } previous && gap < MathF.Abs(previous - written) - Tolerance;
        lastReported = reported;

        if (gap <= Tolerance || ramping)
        {
            rewritten = false;
            if (controller.IsDegraded)
                logger.LogInformation("Fan controller {Controller} runs its duty again, {Duty:0.#} %.", controller.Id, written);

            controller.RunningDuty = null;
            checkedTimestamp = gap > Tolerance ? null : time.GetTimestamp(); // a fan still ramping is checked again next tick
            return false;
        }

        // Once is a lost write. Again, right after writing it again, is a fan that doesn't take its duty.
        if (rewritten)
        {
            if (!controller.IsDegraded)
            {
                logger.LogWarning(
                    "Fan controller {Controller} is degraded: it runs {Running:0.#} % although {Duty:0.#} % was written again. TinyFanControl keeps writing it.",
                    controller.Id,
                    reported,
                    written);
            }

            controller.RunningDuty = reported;
            checkedTimestamp = time.GetTimestamp();
        }
        else
        {
            rewritten = true;
            checkedTimestamp = null;
        }

        TinyFanControlMetrics.RecordDutyRewrite(controller.Id);
        return true;
    }
}
