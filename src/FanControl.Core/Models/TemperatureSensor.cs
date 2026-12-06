using System.Diagnostics;

namespace FanControl.Core.Models;

/// <summary>
/// Represents a temperature sensor that can be periodically refreshed.
/// </summary>
public sealed record class TemperatureSensor
{
    /// <summary>
    /// Default probe interval in milliseconds.
    /// </summary>
    public const int DefaultProbeIntervalMs = 2000;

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
    /// Gets the latest refreshed sensor temperature in °C, or <see langword="null"/> when the hardware gave no reading.
    /// </summary>
    public float? CurrentTemperature { get; private set; }

    /// <summary>
    /// Gets the minimum interval between refresh probes, in milliseconds.
    /// </summary>
    public int ProbeIntervalMs { get; }

    /// <summary>
    /// Gets the delegate used to refresh the current temperature from hardware.
    /// </summary>
    public Func<CancellationToken, ValueTask<float?>>? RefreshHandler { get; init; }

    /// <summary>
    /// Gets or sets the timestamp of the last successful refresh probe.
    /// </summary>
    private long LastRefreshTimestamp { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="TemperatureSensor"/> class.
    /// </summary>
    /// <param name="id">Unique sensor identifier.</param>
    /// <param name="probeIntervalMs">Probe interval in milliseconds.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null, empty, or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="probeIntervalMs"/> is less than or equal to zero.</exception>
    public TemperatureSensor(string id, int probeIntervalMs = DefaultProbeIntervalMs)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(id));

        if (probeIntervalMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(probeIntervalMs), "Probe interval must be greater than 0 milliseconds.");

        Id = id;
        ProbeIntervalMs = probeIntervalMs;
    }

    /// <summary>
    /// Refreshes the sensor temperature using <see cref="RefreshHandler"/> when available.
    /// Refresh is skipped when a cached value exists and the probe interval has not elapsed.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel the refresh operation.</param>
    /// <returns>A task that completes when refresh is finished or skipped.</returns>
    public async Task Refresh(CancellationToken cancellationToken = default)
    {
        if (RefreshHandler is null)
            return;

        var nowTimestamp = Stopwatch.GetTimestamp();
        if (CurrentTemperature is not null
            && !ProbeSchedule.IsDue(LastRefreshTimestamp, nowTimestamp, ProbeIntervalMs))
        {
            return;
        }

        CurrentTemperature = await RefreshHandler(cancellationToken).ConfigureAwait(false);
        LastRefreshTimestamp = nowTimestamp;
    }
}
