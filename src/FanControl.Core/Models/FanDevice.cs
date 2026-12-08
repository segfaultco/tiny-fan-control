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
    /// Gets or sets what drives this fan, or <see langword="null"/> when it can only be monitored. A new
    /// controller takes the next write.
    /// </summary>
    public FanController? FanController { get; set; }

    /// <summary>
    /// Gets a value indicating whether something can drive this fan.
    /// </summary>
    public bool IsControllable => FanController is not null;

    /// <summary>
    /// Gets the latest refreshed fan speed, in RPM, or <see langword="null"/> when the hardware gave no reading.
    /// </summary>
    public float? CurrentSpeed { get; private set; }

    /// <summary>
    /// Gets or sets the delegate used to refresh the current speed from hardware.
    /// </summary>
    public Func<CancellationToken, ValueTask<float?>>? RefreshHandler { get; set; }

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
}
