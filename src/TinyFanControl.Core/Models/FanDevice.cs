namespace TinyFanControl.Core.Models;

/// <summary>
/// Represents a fan device that can be monitored and, when supported, controlled.
/// </summary>
/// <remarks>
/// One live object per fan, shared by everything that refers to it, curves included. Reference equality is identity.
/// </remarks>
public sealed class FanDevice
{
    public string Id { get; }

    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Gets the name of the hardware this device belongs to, such as a GPU or a motherboard chip.
    /// </summary>
    public string HardwareName { get; init; } = string.Empty;

    public HardwareKind HardwareKind { get; init; }

    /// <summary>
    /// Gets what drives this fan, as its backend found, or <see langword="null"/> when it can only be monitored.
    /// </summary>
    public FanController? FanController { get; init; }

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

    public FanDevice(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(id));

        Id = id;
    }

    public async Task Refresh(CancellationToken cancellationToken = default)
    {
        if (RefreshHandler is null)
            return;

        CurrentSpeed = await RefreshHandler(cancellationToken).ConfigureAwait(false);
    }
}
