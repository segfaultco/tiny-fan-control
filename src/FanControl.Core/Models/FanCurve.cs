using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace FanControl.Core.Models;

/// <summary>
/// A named temperature-to-percentage curve: it reads one sensor and drives every fan in <see cref="Fans"/> to the
/// speed the curve gives at that temperature.
/// </summary>
/// <remarks>Equality and hashing use <see cref="Id"/> only, so a curve keeps its identity while its runtime state changes.</remarks>
public sealed class FanCurve : IEquatable<FanCurve>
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
    /// Longest accepted curve name, in characters.
    /// </summary>
    public const int MaxNameLength = 64;

    /// <summary>
    /// Minimum percentage delta required to treat a computed speed as a meaningful change.
    /// </summary>
    private const float PercentageEpsilon = 0.2f;

    /// <summary>
    /// Gets the unique identifier for this curve. It survives edits and restarts.
    /// </summary>
    public Guid Id { get; }

    /// <summary>
    /// Gets the name the user gave this curve.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the fans that receive the computed speed percentage. May be empty: the curve then only tracks its sensor.
    /// </summary>
    public IReadOnlyList<FanDevice> Fans { get; }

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
    /// Gets the last percentage value successfully applied to every fan, or <see langword="null"/> while the fans
    /// are under firmware control.
    /// </summary>
    public float? LastAppliedPercentage { get; private set; }

    /// <summary>
    /// Gets a value indicating whether <see cref="ProbeIntervalMs"/> has passed since the last probe, so the next
    /// <see cref="ApplyAsync"/> reads the sensor.
    /// </summary>
    public bool IsProbeDue => ProbeSchedule.IsDue(LastProbeTimestamp, Stopwatch.GetTimestamp(), ProbeIntervalMs);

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
    /// <param name="name">The curve's display name. Surrounding whitespace is removed.</param>
    /// <param name="sensor">The temperature sensor used for curve evaluation.</param>
    /// <param name="fans">The fans to control. Each fan may appear only once.</param>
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
    /// <param name="id">The curve's identity, or <see langword="null"/> for a new curve.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="sensor"/>, <paramref name="fans"/>, or <paramref name="points"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the name is blank or too long, a fan appears twice, no points are provided, or two points share
    /// the same temperature.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="temperatureHysteresisC"/> is negative or non-finite,
    /// or when <paramref name="probeIntervalMs"/> is less than or equal to zero.
    /// </exception>
    public FanCurve(
            string name,
            TemperatureSensor sensor,
            IEnumerable<FanDevice> fans,
            IEnumerable<(float TemperatureC, int Percentage)> points,
            float temperatureHysteresisC = DefaultTemperatureHysteresisC,
            int probeIntervalMs = DefaultProbeIntervalMs,
            Guid? id = null)
    {
        ArgumentNullException.ThrowIfNull(sensor);
        ArgumentNullException.ThrowIfNull(fans);
        ArgumentNullException.ThrowIfNull(points);

        name = name?.Trim() ?? string.Empty;
        if (name.Length == 0)
            throw new ArgumentException("A fan curve needs a name.", nameof(name));

        if (name.Length > MaxNameLength)
            throw new ArgumentException($"Fan curve names can be at most {MaxNameLength} characters.", nameof(name));

        if (float.IsNaN(temperatureHysteresisC) || float.IsInfinity(temperatureHysteresisC) || temperatureHysteresisC < 0)
            throw new ArgumentOutOfRangeException(nameof(temperatureHysteresisC), "Temperature hysteresis must be a finite value greater than or equal to 0.");

        if (probeIntervalMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(probeIntervalMs), "Probe interval must be greater than 0 milliseconds.");

        var fanList = fans.ToArray();
        if (fanList.Any(fan => fan is null))
            throw new ArgumentException("Fans cannot contain null.", nameof(fans));

        if (fanList.DistinctBy(fan => fan.Id, StringComparer.OrdinalIgnoreCase).Count() != fanList.Length)
            throw new ArgumentException("A fan can appear only once in a curve.", nameof(fans));

        Id = id ?? Guid.NewGuid();
        Name = name;
        Sensor = sensor;
        Fans = fanList;
        TemperatureHysteresisC = temperatureHysteresisC;
        ProbeIntervalMs = probeIntervalMs;
        Points = NormalizePoints(points);
    }

    /// <summary>
    /// Initializes a curve that drives a single fan and is named after it.
    /// </summary>
    /// <param name="fan">The target fan to control.</param>
    /// <param name="sensor">The temperature sensor used for curve evaluation.</param>
    /// <param name="points">The curve points as <c>(TemperatureC, Percentage)</c> tuples.</param>
    /// <param name="temperatureHysteresisC">Optional hysteresis in °C.</param>
    /// <param name="probeIntervalMs">Optional probe interval in milliseconds.</param>
    public FanCurve(
            FanDevice fan,
            TemperatureSensor sensor,
            IEnumerable<(float TemperatureC, int Percentage)> points,
            float temperatureHysteresisC = DefaultTemperatureHysteresisC,
            int probeIntervalMs = DefaultProbeIntervalMs)
        : this(
            DefaultNameFor(fan ?? throw new ArgumentNullException(nameof(fan))),
            sensor,
            [fan],
            points,
            temperatureHysteresisC,
            probeIntervalMs)
    {
    }

    /// <summary>
    /// Returns a copy of this curve, with the same identity and settings, that drives <paramref name="fans"/> instead.
    /// </summary>
    public FanCurve WithFans(IEnumerable<FanDevice> fans) =>
        new(Name, Sensor, fans, Points, TemperatureHysteresisC, ProbeIntervalMs, Id);

    /// <summary>
    /// Refreshes the bound sensor, computes the desired percentage from the current temperature,
    /// and applies that value to every bound fan.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel refresh or fan update operations.</param>
    /// <returns>A task that completes when the speed update operation finishes.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the sensor temperature is unavailable after refresh, or when a fan cannot be controlled.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the computed percentage is rejected by a fan's constraints.
    /// </exception>
    /// <exception cref="AggregateException">Thrown when more than one fan rejects the update.</exception>
    /// <remarks>
    /// A fan that rejects the update does not stop the others from receiving it. The update is retried on the next
    /// call until every fan has accepted it.
    /// </remarks>
    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        var nowTimestamp = Stopwatch.GetTimestamp();
        if (!ProbeSchedule.IsDue(LastProbeTimestamp, nowTimestamp, ProbeIntervalMs))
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

        // Hysteresis only holds a speed the curve has set; released fans take the first reading.
        if (LastAppliedPercentage is not null
            && MathF.Abs(currentTemperature - PreviousTemperature) < TemperatureHysteresisC)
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

        await UpdateFansAsync(desiredPercentage, cancellationToken).ConfigureAwait(false);

        PreviousTemperature = currentTemperature;
        LastAppliedPercentage = desiredPercentage;
    }

    /// <summary>
    /// Hands every fan back to its firmware's automatic control. The next <see cref="ApplyAsync"/> takes them over
    /// again.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel the release.</param>
    /// <returns>A task that completes when every fan is released.</returns>
    /// <exception cref="AggregateException">Thrown when more than one fan could not be released.</exception>
    /// <remarks>A fan that can't be released does not stop the others from being released.</remarks>
    public async Task ReleaseAsync(CancellationToken cancellationToken = default)
    {
        LastAppliedPercentage = null;
        await ForEachFanAsync(fan => fan.ReleaseAsync(cancellationToken), "could not be released").ConfigureAwait(false);
    }

    public bool Equals(FanCurve? other) => other is not null && Id == other.Id;

    public override bool Equals(object? obj) => Equals(obj as FanCurve);

    public override int GetHashCode() => Id.GetHashCode();

    /// <summary>The name a curve gets after its fan: the fan's name, or its id when it has none, cut to <see cref="MaxNameLength"/>.</summary>
    public static string DefaultNameFor(FanDevice fan)
    {
        var name = string.IsNullOrWhiteSpace(fan.Name) ? fan.Id : fan.Name.Trim();
        return name.Length <= MaxNameLength ? name : name[..MaxNameLength];
    }

    // Its own method so the lambda's closure is allocated only on ticks that write, not on every ApplyAsync.
    private Task UpdateFansAsync(float percentage, CancellationToken cancellationToken) =>
        ForEachFanAsync(fan => fan.UpdateSpeed(percentage, cancellationToken), "rejected the update");

    /// <summary>Runs <paramref name="action"/> on every fan, then rethrows what failed: one exception as is, several aggregated.</summary>
    private async Task ForEachFanAsync(Func<FanDevice, Task> action, string failureVerb)
    {
        List<Exception>? failures = null;
        foreach (var fan in Fans)
        {
            try
            {
                await action(fan).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                (failures ??= []).Add(exception);
            }
        }

        if (failures is [var single])
            ExceptionDispatchInfo.Throw(single);

        if (failures is not null)
            throw new AggregateException($"{failures.Count} fans of curve '{Name}' {failureVerb}.", failures);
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
