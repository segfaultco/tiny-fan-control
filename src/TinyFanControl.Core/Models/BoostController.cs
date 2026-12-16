namespace TinyFanControl.Core.Models;

/// <summary>
/// A fan whose firmware keeps running its own curve and takes a boost on top of it, in percent, such as an
/// Alienware fan's boost or a Legion's full-speed toggle (a boost of 100 %).
/// </summary>
public sealed class BoostController : FanController
{
    /// <param name="id">Unique controller identifier.</param>
    /// <param name="maxBoostPercent">The largest boost the hardware accepts, in percent: above 0, at most 100.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null, empty, or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maxBoostPercent"/> is outside (0, 100].</exception>
    public BoostController(string id, float maxBoostPercent)
        : base(id)
    {
        if (!float.IsFinite(maxBoostPercent) || maxBoostPercent <= 0f || maxBoostPercent > 100f)
            throw new ArgumentOutOfRangeException(nameof(maxBoostPercent), "The maximum boost must be above 0 and at most 100 %.");

        MaxBoostPercent = maxBoostPercent;
    }

    public float MaxBoostPercent { get; }

    /// <summary>
    /// Gets the hardware-specific delegate that writes a boost, in percent.
    /// </summary>
    public Func<float, CancellationToken, Task> SetBoostHandler { get; init; } = Unsupported;

    /// <summary>
    /// Gets the boost last written, in percent, or <see langword="null"/> since the fan was released.
    /// </summary>
    public float? Boost { get; private set; }

    /// <summary>Gets the boost the hardware would run for <paramref name="percent"/>: clamped to 0–<see cref="MaxBoostPercent"/>.</summary>
    public float Snap(float percent) => Math.Clamp(percent, 0f, MaxBoostPercent);

    /// <summary>
    /// Writes a boost through <see cref="SetBoostHandler"/>.
    /// </summary>
    /// <param name="percent">The boost, in percent, within 0–<see cref="MaxBoostPercent"/>.</param>
    /// <param name="cancellationToken">A token used to cancel the write.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="percent"/> is non-finite or out of range.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the controller is not acquired.</exception>
    public async Task SetBoostAsync(float percent, CancellationToken cancellationToken = default)
    {
        ThrowUnlessFinite(percent, nameof(percent));
        if (percent < 0f || percent > MaxBoostPercent)
            throw new ArgumentOutOfRangeException(nameof(percent), $"The boost must be within 0–{MaxBoostPercent} %.");

        ThrowUnlessAcquired();

        await SetBoostHandler(percent, cancellationToken).ConfigureAwait(false);
        Boost = percent;
    }

    private protected override Task DriveToMaximumAsync(CancellationToken cancellationToken) =>
        SetBoostHandler(MaxBoostPercent, cancellationToken);

    private protected override void ForgetOutput() => Boost = null;
}
