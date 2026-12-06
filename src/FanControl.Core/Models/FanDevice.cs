namespace FanControl.Core.Models;

/// <summary>
/// Represents a fan device that can be monitored and, when supported, controlled.
/// </summary>
/// <remarks>
/// One live object per fan, shared by everything that refers to it, curves included. Reference equality is identity.
/// </remarks>
public sealed class FanDevice
{
    /// <summary>
    /// Gets the unique identifier for this fan device.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Gets the human-readable fan name.
    /// </summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Gets the name of the hardware this device belongs to, such as a GPU or a motherboard chip.
    /// </summary>
    public string HardwareName { get; init; } = string.Empty;

    /// <summary>
    /// Gets the kind of hardware this device belongs to.
    /// </summary>
    public HardwareKind HardwareKind { get; init; }

    /// <summary>
    /// Gets the minimum accepted speed for this fan, in percent, when defined.
    /// </summary>
    public double? MinimumSpeed { get; init; }

    /// <summary>
    /// Gets the maximum accepted speed for this fan, in percent, when defined.
    /// </summary>
    public double? MaximumSpeed { get; init; }

    /// <summary>
    /// Gets or sets the controller used to apply speed updates. A new controller takes the next write.
    /// </summary>
    public FanController? FanController { get; set; }

    /// <summary>
    /// Gets a value indicating whether this fan supports speed updates.
    /// </summary>
    public bool IsControllable => FanController is not null;

    /// <summary>
    /// Gets the latest refreshed fan speed, in RPM, or <see langword="null"/> when the hardware gave no reading.
    /// </summary>
    public float? CurrentSpeed { get; private set; }

    /// <summary>
    /// Gets the delegate used to refresh the current speed from hardware.
    /// </summary>
    public Func<CancellationToken, ValueTask<float?>>? RefreshHandler { get; init; }

    /// <summary>
    /// Initializes a new instance of the <see cref="FanDevice"/> class.
    /// </summary>
    /// <param name="id">Unique fan identifier.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null, empty, or whitespace.</exception>
    public FanDevice(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(id));

        Id = id;
    }

    /// <summary>
    /// Refreshes the current fan speed using <see cref="RefreshHandler"/> when available.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel the refresh operation.</param>
    /// <returns>A task that completes when refresh is finished.</returns>
    public async Task Refresh(CancellationToken cancellationToken = default)
    {
        if (RefreshHandler is null)
            return;

        CurrentSpeed = await RefreshHandler(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Requests a speed update through the associated <see cref="FanController"/>.
    /// </summary>
    /// <param name="speed">The requested speed percentage.</param>
    /// <param name="cancellationToken">A token used to cancel the update operation.</param>
    /// <returns>A task that completes when the update operation finishes.</returns>
    /// <exception cref="InvalidOperationException">Thrown when this fan is not controllable.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="speed"/> is non-finite or outside configured bounds.</exception>
    public Task UpdateSpeed(float speed, CancellationToken cancellationToken = default)
    {
        var controller = ControllerOrThrow();
        if (float.IsNaN(speed) || float.IsInfinity(speed))
            throw new ArgumentOutOfRangeException(nameof(speed), "Speed must be a finite number.");
        if (MinimumSpeed is not null && speed < MinimumSpeed)
            throw new ArgumentOutOfRangeException(nameof(speed), $"Speed must be >= {MinimumSpeed}.");
        if (MaximumSpeed is not null && speed > MaximumSpeed)
            throw new ArgumentOutOfRangeException(nameof(speed), $"Speed must be <= {MaximumSpeed}.");

        return controller.UpdateSpeed(speed, cancellationToken);
    }

    /// <summary>
    /// Hands the fan back to its firmware's automatic control through the associated <see cref="FanController"/>.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel the release.</param>
    /// <returns>A task that completes when the fan is released.</returns>
    /// <exception cref="InvalidOperationException">Thrown when this fan is not controllable.</exception>
    public Task ReleaseAsync(CancellationToken cancellationToken = default) =>
        ControllerOrThrow().ReleaseAsync(cancellationToken);

    private FanController ControllerOrThrow() =>
        FanController ?? throw new InvalidOperationException("This fan does not support speed updates.");
}
