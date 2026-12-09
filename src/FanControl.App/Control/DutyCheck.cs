using FanControl.Core.Diagnostics;
using FanControl.Core.Models;

namespace FanControl.App.Control;

/// <summary>
/// Checks that a fan runs the duty written to it, against the duty its hardware reports, and says when to write it
/// again.
/// </summary>
/// <remarks>
/// <para>
/// What was written is only what was asked. LibreHardwareMonitor drops a write when another program holds the chip's
/// bus, and says nothing; another fan tool can overwrite one. A write that would change nothing is therefore skipped
/// only while the hardware agrees.
/// </para>
/// <para>
/// A reading is free when the tick reads the fan's chip anyway, for a curve that follows one of its sensors: every
/// such tick checks. Otherwise it costs a read of the chip, so a check is due on the tick after the fan is taken over,
/// on the tick after it was written again, and <see cref="Interval"/> after the last check that found nothing
/// pressing. A changed target isn't checked at once: losing it leaves the fan at the previous target, which the next
/// check sets right.
/// </para>
/// <para>
/// A fan whose reading moves toward the duty written is ramping, and is left to get there. One that stays slower is
/// written again and checked on the next tick; when <see cref="MaxShortfalls"/> checks in a row find it so, the check
/// fails, the app hands the fan back to its firmware, and it stays there for <see cref="GiveUpTime"/>. One that stays
/// faster is written again at the interval and never given up: more air is no risk, and some hardware holds a floor.
/// </para>
/// </remarks>
internal sealed class DutyCheck(DutyController controller, TimeProvider time)
{
    /// <summary>
    /// How far a reported duty may be from the one written, in percent. LibreHardwareMonitor truncates a duty to a
    /// chip's 1/255 steps or a GPU's whole percent, and some chips report whole percent.
    /// </summary>
    internal const float Tolerance = 1f;

    /// <summary>The longest a fan goes without a check when a check costs a read of its chip.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    /// <summary>How many checks in a row may find the fan slower than written, and not ramping, before it is given up.</summary>
    internal const int MaxShortfalls = 3;

    /// <summary>How long a fan that was given up stays with its firmware before it is taken over again.</summary>
    internal static readonly TimeSpan GiveUpTime = TimeSpan.FromMinutes(1);

    /// <summary>When the last check found nothing pressing, or the check was made.</summary>
    private long checkedTimestamp = time.GetTimestamp();

    /// <summary>Whether the next tick checks: after a write that the fan's safety depends on.</summary>
    private bool checkNextTick;

    /// <summary>What the hardware last reported, to tell a fan that ramps from one that is stuck.</summary>
    private float? lastReported;

    /// <summary>How many checks in a row found the fan slower than written, and not ramping.</summary>
    private int shortfalls;

    /// <summary>When the fan was given up, or <see langword="null"/>.</summary>
    private long? gaveUpTimestamp;

    /// <summary>Gets whether this tick should read the fan's chip, for a check.</summary>
    public bool IsDue =>
        controller.Duty is not null && !IsGivenUp && (checkNextTick || time.GetElapsedTime(checkedTimestamp) >= Interval);

    private bool IsGivenUp => gaveUpTimestamp is { } since && time.GetElapsedTime(since) < GiveUpTime;

    /// <summary>Throws while the fan is given up, so that its curve leaves it with its firmware.</summary>
    /// <exception cref="InvalidOperationException">Thrown while the fan is given up.</exception>
    public void ThrowIfGivenUp()
    {
        if (IsGivenUp)
            throw new InvalidOperationException($"Fan controller '{controller.Id}' was given up: it didn't run the duty written to it.");

        gaveUpTimestamp = null;
    }

    /// <summary>
    /// Compares the duty the hardware reported at this tick's update, if that update read one, with the duty written.
    /// </summary>
    /// <returns>Whether to write the duty again, even though the target didn't change.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the fan stayed slower than written for <see cref="MaxShortfalls"/> checks in a row.
    /// </exception>
    public async ValueTask<bool> MustWriteAsync(CancellationToken cancellationToken)
    {
        var reading = await controller.ReadBackAsync(cancellationToken).ConfigureAwait(false);
        if (controller.Duty is not { } written)
        {
            // Under its firmware there is nothing to check, but the reading tells a ramp after the takeover.
            lastReported = reading ?? lastReported;
            shortfalls = 0;
            return false;
        }

        if (reading is not { } reported)
            return false;

        var gap = MathF.Abs(reported - written);
        var ramping = lastReported is { } previous && gap < MathF.Abs(previous - written) - Tolerance;
        lastReported = reported;

        if (gap <= Tolerance || ramping)
        {
            shortfalls = 0;
            checkNextTick = gap > Tolerance;
            checkedTimestamp = time.GetTimestamp();
            return false;
        }

        if (reported > written)
        {
            checkNextTick = false;
            checkedTimestamp = time.GetTimestamp();
        }
        else if (++shortfalls >= MaxShortfalls)
        {
            shortfalls = 0;
            gaveUpTimestamp = time.GetTimestamp();
            throw new InvalidOperationException(
                $"Fan controller '{controller.Id}' runs at {reported:0.#} % although {written:0.#} % was written {MaxShortfalls} times; it stays with its firmware for {GiveUpTime.TotalSeconds:0} s.");
        }
        else
        {
            checkNextTick = true;
        }

        FanControlMetrics.RecordDutyRewrite(controller.Id);
        return true;
    }

    /// <summary>Notes that the fan was just taken over, so that the next tick checks the first duty it was given.</summary>
    public void TakenOver() => checkNextTick = true;
}
