using System.Diagnostics;

namespace FanControl.Core.Models;

/// <summary>
/// Represents a temperature-to-percentage fan curve bound to a specific fan and sensor.
/// </summary>
public sealed record class FanCurve
{
    /// <summary>
    /// Default sensor probe interval, in milliseconds, used when no explicit value is provided.
    /// </summary>
    public const int DefaultProbeIntervalMs = 2000;

    /// <summary>
    /// Default temperature hysteresis, in °C, used to suppress small oscillating updates.
    /// </summary>
    public const float DefaultTemperatureHysteresisC = 1f;

    /// <summary>
    /// Minimum percentage delta required to treat a computed speed as a meaningful change.
    /// </summary>
    private const float PercentageEpsilon = 0.2f;

    /// <summary>
    /// Gets the unique identifier for this fan curve instance.
    /// Equality and hashing are based solely on this value.
    /// </summary>
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>
    /// Gets the fan device that receives the computed speed percentage.
    /// </summary>
    public FanDevice Fan { get; }

    /// <summary>
    /// Gets the temperature sensor used to evaluate this curve.
    /// </summary>
    public TemperatureSensor Sensor { get; }

    /// <summary>
    /// Gets the temperature hysteresis in °C used to suppress small oscillating updates.
    /// A value of <c>0</c> disables hysteresis.
    /// </summary>
    public float TemperatureHysteresisC { get; }

    /// <summary>
    /// Gets the normalized, temperature-ordered curve points as <c>(TemperatureC, Percentage)</c> tuples.
    /// </summary>
    public IReadOnlyList<(float TemperatureC, int Percentage)> Points { get; }

    /// <summary>
    /// Gets the minimum interval between sensor probes for this curve, in milliseconds.
    /// </summary>
    public int ProbeIntervalMs { get; }

    /// <summary>
    /// Gets the last percentage value successfully applied to the target fan.
    /// </summary>
    public float? LastAppliedPercentage { get; private set; }

    /// <summary>
    /// Gets or sets the previous temperature used for hysteresis comparisons.
    /// </summary>
    private float PreviousTemperature { get; set; }

    /// <summary>
    /// Gets or sets the timestamp for the last sensor probe attempt.
    /// </summary>
    private long LastProbeTimestamp { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="FanCurve"/> class.
    /// </summary>
    /// <param name="fan">The target fan to control.</param>
    /// <param name="sensor">The temperature sensor used for curve evaluation.</param>
    /// <param name="points">
    /// The curve points as <c>(TemperatureC, Percentage)</c> tuples.
    /// Points are validated, sorted by <c>TemperatureC</c>, and must have unique temperatures.
    /// </param>
    /// <param name="temperatureHysteresisC">
    /// Optional hysteresis in °C. When greater than zero, fan speed updates are skipped
    /// until the sensor temperature changes by at least this amount since the last applied update.
    /// </param>
    /// <param name="probeIntervalMs">
    /// Optional probe interval in milliseconds used to throttle sensor refreshes.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="fan"/>, <paramref name="sensor"/>, or <paramref name="points"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when no points are provided or when two points share the same temperature.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="temperatureHysteresisC"/> is negative or non-finite,
    /// or when <paramref name="probeIntervalMs"/> is less than or equal to zero.
    /// </exception>
    public FanCurve(
            FanDevice fan,
            TemperatureSensor sensor,
            IEnumerable<(float TemperatureC, int Percentage)> points,
                float temperatureHysteresisC = DefaultTemperatureHysteresisC,
                int probeIntervalMs = DefaultProbeIntervalMs)
    {
        ArgumentNullException.ThrowIfNull(fan);
        ArgumentNullException.ThrowIfNull(sensor);
        ArgumentNullException.ThrowIfNull(points);

        if (float.IsNaN(temperatureHysteresisC) || float.IsInfinity(temperatureHysteresisC) || temperatureHysteresisC < 0)
            throw new ArgumentOutOfRangeException(nameof(temperatureHysteresisC), "Temperature hysteresis must be a finite value greater than or equal to 0.");

        if (probeIntervalMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(probeIntervalMs), "Probe interval must be greater than 0 milliseconds.");

        Fan = fan;
        Sensor = sensor;
        TemperatureHysteresisC = temperatureHysteresisC;
        ProbeIntervalMs = probeIntervalMs;
        Points = NormalizePoints(points);
    }

    /// <summary>
    /// Refreshes the bound sensor, computes the desired percentage from the current temperature,
    /// and applies that value to the bound fan.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel refresh or fan update operations.</param>
    /// <returns>A task that completes when the speed update operation finishes.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the sensor temperature is unavailable after refresh, or when the fan cannot be controlled.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the computed percentage is rejected by the fan constraints.
    /// </exception>
    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        var nowTimestamp = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(LastProbeTimestamp, nowTimestamp).TotalMilliseconds < ProbeIntervalMs)
        {
            return;
        }

        await Sensor.Refresh(cancellationToken).ConfigureAwait(false);
        LastProbeTimestamp = nowTimestamp;

        if (Sensor.CurrentTemperature is null)
            throw new InvalidOperationException("Cannot apply fan curve because sensor temperature is unavailable.");

        if (float.IsNaN(Sensor.CurrentTemperature.Value) || float.IsInfinity(Sensor.CurrentTemperature.Value))
            throw new InvalidOperationException("Cannot apply fan curve because sensor temperature is non-finite.");

        var currentTemperature = Sensor.CurrentTemperature.Value;

        if (MathF.Abs(currentTemperature - PreviousTemperature) < TemperatureHysteresisC)
        {
            return;
        }

        var desiredPercentage = InterpolatePercentage(currentTemperature);

        if (LastAppliedPercentage is not null
            && MathF.Abs(desiredPercentage - LastAppliedPercentage.Value) < PercentageEpsilon)
        {
            PreviousTemperature = currentTemperature;
            return;
        }

        await Fan.UpdateSpeed(desiredPercentage, cancellationToken).ConfigureAwait(false);
        PreviousTemperature = currentTemperature;
        LastAppliedPercentage = desiredPercentage;
    }

    private static IReadOnlyList<(float TemperatureC, int Percentage)> NormalizePoints(
            IEnumerable<(float TemperatureC, int Percentage)> points)
    {
        var normalized = points
                .Select(point => (point.TemperatureC, Math.Clamp(point.Percentage, 0, 100)))
                .OrderBy(point => point.TemperatureC)
                .ToArray();

        if (normalized.Length == 0)
            throw new ArgumentException("At least one fan curve point is required.", nameof(points));

        for (var index = 1; index < normalized.Length; index++)
        {
            if (normalized[index - 1].TemperatureC == normalized[index].TemperatureC)
            {
                throw new ArgumentException(
                        "Fan curve temperatures must be unique.",
                        nameof(points));
            }
        }

        return normalized;
    }

    private float InterpolatePercentage(float temperatureC)
    {
        if (Points.Count == 1)
            return Points[0].Percentage;

        if (temperatureC <= Points[0].TemperatureC)
            return Points[0].Percentage;

        if (temperatureC >= Points[^1].TemperatureC)
            return Points[^1].Percentage;

        for (var index = 1; index < Points.Count; index++)
        {
            var upperPoint = Points[index];
            if (temperatureC > upperPoint.TemperatureC)
                continue;

            var lowerPoint = Points[index - 1];
            var ratio = (temperatureC - lowerPoint.TemperatureC) / (upperPoint.TemperatureC - lowerPoint.TemperatureC);

            return lowerPoint.Percentage + ((upperPoint.Percentage - lowerPoint.Percentage) * ratio);
        }

        return Points[^1].Percentage;
    }
}
