namespace TinyFanControl.Core.Models;

/// <summary>
/// One of a fan's discrete speeds.
/// </summary>
/// <param name="Label">What the hardware or its vendor calls the level, e.g. "2" or "High".</param>
/// <param name="Percent">Roughly how fast the fan runs at this level, in percent of full speed.</param>
public sealed record FanLevel(string Label, float Percent);

/// <summary>
/// A fan that runs at one of a few discrete levels, such as a ThinkPad's 0–7 or Dell SMM's 0–2.
/// </summary>
/// <remarks>The hardware is told a level by its index in <see cref="Levels"/>.</remarks>
public sealed class LevelController : FanController
{
    /// <param name="id">Unique controller identifier.</param>
    /// <param name="levels">The levels, slowest first; at least two, with strictly rising percentages within 0–100 %.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="id"/> is blank, or the levels are fewer than two, out of order, or out of range.
    /// </exception>
    public LevelController(string id, IEnumerable<FanLevel> levels)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(levels);

        var levelList = levels.ToArray();
        if (levelList.Length < 2)
            throw new ArgumentException("A level fan needs at least two levels.", nameof(levels));

        for (var index = 0; index < levelList.Length; index++)
        {
            var percent = levelList[index].Percent;
            if (!float.IsFinite(percent) || percent < 0f || percent > 100f)
                throw new ArgumentException("Level percentages must be within 0–100 %.", nameof(levels));

            if (index > 0 && percent <= levelList[index - 1].Percent)
                throw new ArgumentException("Levels must be ordered from slowest to fastest.", nameof(levels));
        }

        Levels = levelList;
    }

    /// <summary>Gets the levels, slowest first.</summary>
    public IReadOnlyList<FanLevel> Levels { get; }

    /// <summary>
    /// Gets the hardware-specific delegate that writes a level, by its index in <see cref="Levels"/>.
    /// </summary>
    public Func<int, CancellationToken, Task> SetLevelHandler { get; init; } = Unsupported;

    /// <summary>
    /// Gets the index in <see cref="Levels"/> last written, or <see langword="null"/> since the fan was released.
    /// </summary>
    public int? Level { get; private set; }

    /// <summary>
    /// Writes a level through <see cref="SetLevelHandler"/>.
    /// </summary>
    /// <param name="level">The level's index in <see cref="Levels"/>.</param>
    /// <param name="cancellationToken">A token used to cancel the write.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="level"/> is not an index in <see cref="Levels"/>.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the controller is not acquired.</exception>
    public async Task SetLevelAsync(int level, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(level, Levels.Count);
        ThrowUnlessAcquired();

        await SetLevelHandler(level, cancellationToken).ConfigureAwait(false);
        Level = level;
    }

    private protected override Task DriveToMaximumAsync(CancellationToken cancellationToken) =>
        SetLevelHandler(Levels.Count - 1, cancellationToken);

    private protected override void ForgetOutput() => Level = null;
}
