namespace FanControl.Core.Models;

/// <summary>
/// Represents a hardware-backed fan controller capable of applying speed updates.
/// </summary>
public sealed record class FanController
{
    /// <summary>
    /// Gets the fallback speed update handler used when no controller operation is configured.
    /// </summary>
    private static Func<float, CancellationToken, Task> UnsupportedUpdateSpeedHandler { get; } = (_, _) => throw new InvalidOperationException("This fan controller does not support speed updates.");

    /// <summary>
    /// Gets the unique identifier for this fan controller.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Gets the human-readable controller name.
    /// </summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Gets the hardware-specific delegate that applies a speed value.
    /// </summary>
    public Func<float, CancellationToken, Task> UpdateSpeedHandler { get; init; } = UnsupportedUpdateSpeedHandler;

    /// <summary>
    /// Gets the hardware-specific delegate that hands the fan back to its firmware's automatic control, or
    /// <see langword="null"/> when the hardware has no such mode.
    /// </summary>
    public Func<CancellationToken, Task>? ReleaseHandler { get; init; }

    /// <summary>
    /// Initializes a new instance of the <see cref="FanController"/> class.
    /// </summary>
    /// <param name="id">Unique controller identifier.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null, empty, or whitespace.</exception>
    public FanController(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(id));

        Id = id;
    }

    /// <summary>
    /// Applies a speed update through the configured <see cref="UpdateSpeedHandler"/>.
    /// </summary>
    /// <param name="speed">The requested speed percentage.</param>
    /// <param name="cancellationToken">A token used to cancel the update operation.</param>
    /// <returns>A task that completes when the update operation finishes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="speed"/> is non-finite.</exception>
    public Task UpdateSpeed(float speed, CancellationToken cancellationToken = default)
    {
        if (float.IsNaN(speed) || float.IsInfinity(speed))
            throw new ArgumentOutOfRangeException(nameof(speed), "Speed must be a finite number.");

        return UpdateSpeedHandler(speed, cancellationToken);
    }

    /// <summary>
    /// Hands the fan back to its firmware's automatic control. Hardware without that mode is driven to full speed
    /// instead, its only other safe state.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel the release.</param>
    /// <returns>A task that completes when the fan is released.</returns>
    public Task ReleaseAsync(CancellationToken cancellationToken = default) =>
        ReleaseHandler?.Invoke(cancellationToken) ?? UpdateSpeed(100f, cancellationToken);
}
