namespace FanControl.Core.Models;

/// <summary>
/// What drives a fan. A fan is driven in one of four ways, one subclass each: a duty cycle the host recomputes every
/// tick (<see cref="DutyController"/>), discrete levels (<see cref="LevelController"/>), a table the firmware runs on
/// its own (<see cref="FirmwareCurveController"/>), or a boost on top of the firmware's control
/// (<see cref="BoostController"/>). No other kind can derive from it, so a <c>switch</c> over the four covers every fan.
/// </summary>
/// <remarks>
/// <para>
/// A controller starts under its firmware's automatic control. <see cref="AcquireAsync"/> takes it over, only an
/// acquired controller accepts writes, and <see cref="ReleaseAsync"/> hands it back.
/// </para>
/// <para>
/// One live object per controller. Each kind remembers what it was last set to, so the app can skip writes that
/// change nothing and clients can show what the fan was told.
/// </para>
/// </remarks>
public abstract class FanController
{
    private protected FanController(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(id));

        Id = id;
    }

    /// <summary>
    /// Gets the unique identifier for this fan controller.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Gets the human-readable controller name.
    /// </summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Gets the hardware-specific delegate that takes the fan from its firmware, e.g. switches an embedded controller
    /// to manual mode, or <see langword="null"/> when the first write takes control by itself.
    /// </summary>
    public Func<CancellationToken, Task>? AcquireHandler { get; init; }

    /// <summary>
    /// Gets the hardware-specific delegate that hands the fan back to its firmware's automatic control, or
    /// <see langword="null"/> when the hardware has no such mode.
    /// </summary>
    public Func<CancellationToken, Task>? ReleaseHandler { get; init; }

    /// <summary>
    /// Gets a value indicating whether the fan was taken from its firmware and not handed back since.
    /// </summary>
    public bool IsAcquired { get; private set; }

    /// <summary>
    /// Takes the fan from its firmware, so that it accepts writes. Does nothing when it is already acquired.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel the acquisition.</param>
    /// <returns>A task that completes when the fan accepts writes.</returns>
    public async Task AcquireAsync(CancellationToken cancellationToken = default)
    {
        if (IsAcquired)
            return;

        if (AcquireHandler is not null)
            await AcquireHandler(cancellationToken).ConfigureAwait(false);

        IsAcquired = true;
    }

    /// <summary>Runs the fan as fast as the hardware allows, until the next write or release.</summary>
    /// <remarks>What the controller was last set to is forgotten, so that the next write goes through whatever it is.</remarks>
    /// <param name="cancellationToken">A token used to cancel the write.</param>
    /// <exception cref="InvalidOperationException">Thrown when the controller is not acquired.</exception>
    public Task RunAtMaximumAsync(CancellationToken cancellationToken = default)
    {
        ThrowUnlessAcquired();
        ForgetOutput();
        return DriveToMaximumAsync(cancellationToken);
    }

    /// <summary>
    /// Hands the fan back to its firmware's automatic control. Hardware without that mode is driven to its maximum
    /// instead, its only other safe state.
    /// </summary>
    /// <remarks>
    /// Releases a controller this run never acquired too: after a crash, the hardware may still hold what the
    /// previous run wrote. What the controller was last set to is forgotten first, so that a release that fails
    /// still makes the next write go through.
    /// </remarks>
    /// <param name="cancellationToken">A token used to cancel the release.</param>
    /// <returns>A task that completes when the fan is released.</returns>
    public async Task ReleaseAsync(CancellationToken cancellationToken = default)
    {
        IsAcquired = false;
        ForgetOutput();
        await (ReleaseHandler?.Invoke(cancellationToken) ?? DriveToMaximumAsync(cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>Releases every one of <paramref name="controllers"/>. One that fails doesn't stop the others.</summary>
    /// <exception cref="AggregateException">Thrown after all were tried, when any failed.</exception>
    public static async Task ReleaseAllAsync(IEnumerable<FanController> controllers, CancellationToken cancellationToken = default)
    {
        List<Exception>? failures = null;
        foreach (var controller in controllers)
        {
            try
            {
                await controller.ReleaseAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                (failures ??= []).Add(exception);
            }
        }

        if (failures is not null)
            throw new AggregateException("Some fans could not be handed back to their firmware.", failures);
    }

    /// <summary>Writes the highest output the hardware has, without the acquisition check.</summary>
    private protected abstract Task DriveToMaximumAsync(CancellationToken cancellationToken);

    /// <summary>Clears what the controller remembers it was last set to.</summary>
    private protected abstract void ForgetOutput();

    private protected void ThrowUnlessAcquired()
    {
        if (!IsAcquired)
            throw new InvalidOperationException($"Fan controller '{Id}' must be acquired before it is written to.");
    }

    private protected static void ThrowUnlessFinite(float value, string parameterName)
    {
        if (!float.IsFinite(value))
            throw new ArgumentOutOfRangeException(parameterName, "The value must be a finite number.");
    }

    private protected static Task Unsupported<T>(T value, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("This fan controller has no write operation configured.");
}
