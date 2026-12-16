namespace TinyFanControl.Core.Models;

/// <summary>
/// A temperature sensor and its latest reading.
/// </summary>
public sealed class TemperatureSensor
{
    /// <summary>Hotter than any chip gets, in °C.</summary>
    public const float MaxTemperature = 125f;

    /// <summary>
    /// Gets the unique identifier for this temperature sensor.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Gets the human-readable sensor name.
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
    /// Gets the latest refreshed sensor temperature in °C, or <see langword="null"/> when the hardware gave no reading, or
    /// one that can't be true: many sensors read 0 or 127 for none, and a curve that believed a 0 would slow its fans.
    /// </summary>
    public float? CurrentTemperature { get; private set; }

    /// <summary>
    /// Gets or sets the delegate that gives the temperature the last update read from the hardware.
    /// </summary>
    public Func<CancellationToken, ValueTask<float?>>? RefreshHandler { get; set; }

    /// <summary>
    /// Gets the delegate that tells whether the hardware is asleep, for hardware that sleeps.
    /// </summary>
    public Func<bool>? IsAsleepHandler { get; init; }

    /// <summary>
    /// Gets whether the hardware is powered down and gives no readings until something uses it, as a laptop's GPU does.
    /// Nothing is wrong with the sensor then, but no curve can follow it.
    /// </summary>
    public bool IsAsleep => IsAsleepHandler?.Invoke() ?? false;

    /// <summary>
    /// Initializes a new instance of the <see cref="TemperatureSensor"/> class.
    /// </summary>
    /// <param name="id">Unique sensor identifier.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null, empty, or whitespace.</exception>
    public TemperatureSensor(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(id));

        Id = id;
    }

    /// <summary>
    /// Refreshes the sensor temperature using <see cref="RefreshHandler"/> when available.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel the refresh operation.</param>
    /// <returns>A task that completes when refresh is finished.</returns>
    public async Task Refresh(CancellationToken cancellationToken = default)
    {
        if (RefreshHandler is null)
            return;

        var reading = await RefreshHandler(cancellationToken).ConfigureAwait(false);
        CurrentTemperature = reading is > 0f and <= MaxTemperature ? reading : null;
    }
}
