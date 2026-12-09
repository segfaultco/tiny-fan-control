using FanControl.Core.Models;

namespace FanControl.App.Control;

/// <summary>
/// Maps the curve's target onto a fan's discrete levels without flapping between two of them.
/// </summary>
/// <remarks>
/// <para>
/// The boundary between two neighbouring levels sits halfway between their percentages. Around it is a band, a fifth
/// of the gap between the levels wide: the fan only moves up once the target is past the band's top, and only down once
/// it is below the band's bottom, so a target hovering at a boundary keeps the level it has.
/// </para>
/// <para>
/// The fan also stays at a level for <see cref="MinimumDwell"/> before it steps down. It steps up at once: a fan that
/// is too slow is the risk, one that is too fast is only noise.
/// </para>
/// </remarks>
internal sealed class QuantizedStrategy : IFanControlStrategy
{
    /// <summary>How long a fan stays at a level before it may step down.</summary>
    internal static readonly TimeSpan MinimumDwell = TimeSpan.FromSeconds(10);

    /// <summary>The band around each boundary, as a fraction of the gap between its two levels.</summary>
    private const float BandFraction = 0.2f;

    private readonly LevelController controller;
    private readonly TimeProvider time;

    /// <summary>When the fan reached its level; a new plan starts the dwell over rather than step down at once.</summary>
    private long levelTimestamp;

    public QuantizedStrategy(LevelController controller, TimeProvider time)
    {
        this.controller = controller;
        this.time = time;
        levelTimestamp = time.GetTimestamp();
    }

    public FanController Controller => controller;

    public bool NeedsReadBack => false;

    public async ValueTask ApplyAsync(float targetPercentage, CancellationToken cancellationToken)
    {
        var current = controller.Level;
        var level = NextLevel(controller.Levels, current, targetPercentage);
        if (level == current)
            return;

        if (level < current && time.GetElapsedTime(levelTimestamp) < MinimumDwell)
            return;

        await controller.AcquireAsync(cancellationToken).ConfigureAwait(false);
        await controller.SetLevelAsync(level, cancellationToken).ConfigureAwait(false);
        levelTimestamp = time.GetTimestamp();
    }

    /// <summary>
    /// Gets the level for <paramref name="targetPercentage"/>. From a known level, a boundary only counts once the
    /// target is past its band; with no level yet, the nearest level wins.
    /// </summary>
    internal static int NextLevel(IReadOnlyList<FanLevel> levels, int? current, float targetPercentage)
    {
        if (current is not { } level)
        {
            level = 0;
            while (level < levels.Count - 1 && targetPercentage >= Boundary(levels, level))
                level++;

            return level;
        }

        while (level < levels.Count - 1 && targetPercentage >= Boundary(levels, level) + HalfBand(levels, level))
            level++;

        while (level > 0 && targetPercentage <= Boundary(levels, level - 1) - HalfBand(levels, level - 1))
            level--;

        return level;
    }

    /// <summary>Gets the percentage halfway between level <paramref name="lower"/> and the next one up.</summary>
    private static float Boundary(IReadOnlyList<FanLevel> levels, int lower) =>
        (levels[lower].Percent + levels[lower + 1].Percent) / 2f;

    private static float HalfBand(IReadOnlyList<FanLevel> levels, int lower) =>
        (levels[lower + 1].Percent - levels[lower].Percent) * BandFraction / 2f;
}
