namespace TinyFanControl.Core.Models;

/// <summary>
/// A fan driven by a duty cycle, in percent of full speed, that the host recomputes every tick: a desktop fan header,
/// a GPU fan, some handheld embedded controllers.
/// </summary>
public sealed class DutyController : FanController
{
    /// <param name="id">Unique controller identifier.</param>
    /// <param name="minPercent">The lowest duty the hardware accepts; some fans stall below a minimum.</param>
    /// <param name="maxPercent">The highest duty the hardware accepts.</param>
    /// <param name="stepPercent">The duty resolution of the hardware, or 0 when it takes any value.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null, empty, or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the limits are not finite, fall outside 0–100 %, are out of order, or the step is negative.
    /// </exception>
    public DutyController(string id, float minPercent = 0f, float maxPercent = 100f, float stepPercent = 0f)
        : base(id)
    {
        if (!float.IsFinite(minPercent) || minPercent < 0f)
            throw new ArgumentOutOfRangeException(nameof(minPercent), "The minimum duty must be a finite value >= 0.");

        if (!float.IsFinite(maxPercent) || maxPercent > 100f || maxPercent < minPercent)
            throw new ArgumentOutOfRangeException(nameof(maxPercent), "The maximum duty must be finite, at most 100 and at least the minimum.");

        if (!float.IsFinite(stepPercent) || stepPercent < 0f)
            throw new ArgumentOutOfRangeException(nameof(stepPercent), "The duty step must be a finite value >= 0.");

        MinPercent = minPercent;
        MaxPercent = maxPercent;
        StepPercent = stepPercent;
    }

    public float MinPercent { get; }

    public float MaxPercent { get; }

    /// <summary>Gets the duty resolution of the hardware, in percent, or 0 when it takes any value.</summary>
    public float StepPercent { get; }

    /// <summary>
    /// Gets the hardware-specific delegate that writes a duty, in percent. Every call writes, even a duty the hardware
    /// was already given: a write is how a duty the hardware lost is set again.
    /// </summary>
    public Func<float, CancellationToken, Task> SetDutyHandler { get; init; } = Unsupported;

    /// <summary>
    /// Gets or sets the delegate that gives the duty the hardware reported at the session's last update, in percent, or
    /// <see langword="null"/> when that update didn't read it; <see langword="null"/> itself for hardware that can't
    /// tell.
    /// </summary>
    /// <remarks>
    /// Unlike other readings, an old one is never given: the reading is compared with what was written since.
    /// </remarks>
    public Func<CancellationToken, ValueTask<float?>>? ReadBackHandler { get; set; }

    /// <summary>
    /// Gets the duty last written, in percent, or <see langword="null"/> since the fan was released. It is what the
    /// fan was told, not what it runs: hardware can lose a write without saying so.
    /// </summary>
    public float? Duty { get; private set; }

    /// <summary>
    /// Gets or sets the duty the hardware reports running instead of <see cref="Duty"/>, in percent, while the fan is
    /// degraded: it ran another duty even after it was written again. <see langword="null"/> while it runs its duty,
    /// and when nobody checks it. Forgotten with <see cref="Duty"/> when the fan is released.
    /// </summary>
    public float? RunningDuty { get; set; }

    /// <summary>Gets a value indicating whether the fan doesn't run the duty written to it; see <see cref="RunningDuty"/>.</summary>
    public bool IsDegraded => RunningDuty is not null;

    /// <summary>
    /// Gets the duty the hardware would run for <paramref name="percent"/>: rounded to <see cref="StepPercent"/>, then
    /// clamped to the limits.
    /// </summary>
    public float Snap(float percent)
    {
        var stepped = StepPercent > 0f ? MathF.Round(percent / StepPercent) * StepPercent : percent;
        return Math.Clamp(stepped, MinPercent, MaxPercent);
    }

    /// <summary>
    /// Writes a duty through <see cref="SetDutyHandler"/>.
    /// </summary>
    /// <param name="percent">The duty, in percent, within the limits.</param>
    /// <param name="cancellationToken">A token used to cancel the write.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="percent"/> is non-finite or outside the limits.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the controller is not acquired.</exception>
    public async Task SetDutyAsync(float percent, CancellationToken cancellationToken = default)
    {
        ThrowUnlessFinite(percent, nameof(percent));
        if (percent < MinPercent || percent > MaxPercent)
            throw new ArgumentOutOfRangeException(nameof(percent), $"The duty must be within {MinPercent}–{MaxPercent} %.");

        ThrowUnlessAcquired();

        await SetDutyHandler(percent, cancellationToken).ConfigureAwait(false);
        Duty = percent;
    }

    /// <summary>
    /// Gets the duty the hardware reported at the session's last update, in percent, through
    /// <see cref="ReadBackHandler"/>.
    /// </summary>
    /// <returns>The duty, or <see langword="null"/> when the last update didn't read it or the hardware can't tell.</returns>
    public ValueTask<float?> ReadBackAsync(CancellationToken cancellationToken = default) =>
        ReadBackHandler?.Invoke(cancellationToken) ?? ValueTask.FromResult<float?>(null);

    private protected override Task DriveToMaximumAsync(CancellationToken cancellationToken) =>
        SetDutyHandler(MaxPercent, cancellationToken);

    private protected override void ForgetOutput() => (Duty, RunningDuty) = (null, null);
}
