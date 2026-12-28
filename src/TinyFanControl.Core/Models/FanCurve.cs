namespace TinyFanControl.Core.Models;

/// <summary>
/// A named temperature-to-percentage curve, as the user drew it: it reads one sensor and gives the percentage the
/// fans in <see cref="Fans"/> should run at. How each fan gets there depends on what drives it; the app plans that.
/// </summary>
/// <remarks>Equality and hashing use <see cref="Id"/> only, so a curve keeps its identity while its runtime state changes.</remarks>
public sealed class FanCurve : IEquatable<FanCurve>
{
    /// <summary>
    /// Default sensor probe interval, in milliseconds, used when no explicit value is provided.
    /// </summary>
    public const int DefaultProbeIntervalMs = 2000;

    /// <summary>
    /// Shortest accepted sensor probe interval, in milliseconds. It is 96 ticks of Windows' 15.625 ms clock, which timers
    /// fire on, as <see cref="DefaultProbeIntervalMs"/> is 128.
    /// </summary>
    public const int MinimumProbeIntervalMs = 1500;

    /// <summary>
    /// Longest accepted sensor probe interval, in milliseconds: between two probes the fans don't follow the temperature.
    /// </summary>
    public const int MaximumProbeIntervalMs = 60_000;

    /// <summary>
    /// Default temperature hysteresis, in °C, used to suppress small oscillating updates.
    /// </summary>
    public const float DefaultTemperatureHysteresisC = 2f;

    /// <summary>
    /// Largest accepted temperature hysteresis, in °C. It holds the target while the temperature rises too, so it is also how
    /// far the fans may run behind the curve.
    /// </summary>
    public const float MaximumTemperatureHysteresisC = 5f;

    /// <summary>
    /// Longest accepted curve name, in characters.
    /// </summary>
    public const int MaxNameLength = 64;

    /// <summary>
    /// Most points a curve accepts. Every snapshot has every curve's points, and a client refuses a snapshot that is too long.
    /// </summary>
    public const int MaxPoints = 16;

    /// <summary>
    /// Most curves there can be, for the same reason.
    /// </summary>
    public const int MaxCurves = 64;

    /// <summary>
    /// Gets the unique identifier for this curve. It survives edits and restarts.
    /// </summary>
    public Guid Id { get; }

    /// <summary>Gets <see cref="Id"/> formatted as a string, cached once for snapshot serialization.</summary>
    public string IdString { get; }

    public string Name { get; }

    /// <summary>
    /// Gets the fans that receive the computed speed percentage. May be empty: the curve then only tracks its sensor.
    /// </summary>
    public IReadOnlyList<FanDevice> Fans { get; }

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
    /// Gets the percentage the curve gives at its last reading, held within the hysteresis, or <see langword="null"/>
    /// since <see cref="Reset"/>.
    /// </summary>
    public float? TargetPercentage { get; private set; }

    /// <summary>
    /// How much of the probe interval must have passed for a probe to be due. The daemon ticks as often as a curve
    /// probes by default, and Windows timers fire up to 16 ms early: waiting out the whole interval would skip those ticks.
    /// </summary>
    public const double DueFraction = 0.9;

    /// <summary>
    /// Gets a value indicating whether <see cref="ProbeIntervalMs"/> has passed since the last probe, so the next
    /// <see cref="UpdateTargetAsync"/> reads the sensor.
    /// </summary>
    public bool IsProbeDue
    {
        get
        {
            var lastProbe = Interlocked.Read(ref lastProbeTimestamp);
            return lastProbe == NeverProbed || time.GetElapsedTime(lastProbe).TotalMilliseconds >= ProbeIntervalMs * DueFraction;
        }
    }

    /// <summary>
    /// Gets how long until <see cref="ProbeIntervalMs"/> has passed since the last probe, or <see cref="TimeSpan.Zero"/>
    /// when the curve has not been probed yet or its interval has elapsed.
    /// </summary>
    /// <remarks>
    /// Counts to the full <see cref="ProbeIntervalMs"/> rather than <see cref="DueFraction"/>, so a wake that lands
    /// slightly early on a coarse timer still satisfies <see cref="IsProbeDue"/>.
    /// </remarks>
    public TimeSpan TimeUntilNextProbe
    {
        get
        {
            var lastProbe = Interlocked.Read(ref lastProbeTimestamp);
            if (lastProbe == NeverProbed)
                return TimeSpan.Zero;

            var remaining = TimeSpan.FromMilliseconds(ProbeIntervalMs) - time.GetElapsedTime(lastProbe);
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Gets the temperature <see cref="TargetPercentage"/> was set at, in °C, which the hysteresis is measured from, or
    /// <see langword="null"/> since <see cref="Reset"/>.
    /// </summary>
    public float? TargetTemperatureC { get; private set; }

    /// <summary>
    /// Timestamp for the last sensor probe attempt, or <see cref="NeverProbed"/> since creation or <see cref="Reset"/>.
    /// Accessed via <see cref="Interlocked"/> so the daemon can read <see cref="TimeUntilNextProbe"/> outside the app's gate.
    /// </summary>
    private long lastProbeTimestamp = NeverProbed;

    private const long NeverProbed = long.MinValue;

    private readonly TimeProvider time;

    /// <param name="name">The curve's display name. Surrounding whitespace is removed.</param>
    /// <param name="sensor">The temperature sensor used for curve evaluation.</param>
    /// <param name="fans">The fans to control. Each fan may appear only once.</param>
    /// <param name="points">
    /// The curve points as <c>(TemperatureC, Percentage)</c> tuples.
    /// Points are validated, sorted by <c>TemperatureC</c>, and must have unique temperatures.
    /// </param>
    /// <param name="temperatureHysteresisC">
    /// Optional hysteresis in °C. When greater than zero, the target is held until the sensor temperature moves by at
    /// least this amount from the temperature it was set at.
    /// </param>
    /// <param name="probeIntervalMs">
    /// Optional probe interval in milliseconds used to throttle sensor refreshes.
    /// </param>
    /// <param name="id">The curve's identity, or <see langword="null"/> for a new curve.</param>
    /// <param name="time">The clock; tests pass one they move.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="sensor"/>, <paramref name="fans"/>, or <paramref name="points"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the name is blank or too long, a fan appears twice, there are no points or more than
    /// <see cref="MaxPoints"/>, a point's temperature is non-finite, or two points share the same temperature.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="temperatureHysteresisC"/> is not between 0 and <see cref="MaximumTemperatureHysteresisC"/>,
    /// or <paramref name="probeIntervalMs"/> not between <see cref="MinimumProbeIntervalMs"/> and
    /// <see cref="MaximumProbeIntervalMs"/>.
    /// </exception>
    public FanCurve(
            string name,
            TemperatureSensor sensor,
            IEnumerable<FanDevice> fans,
            IEnumerable<(float TemperatureC, int Percentage)> points,
            float temperatureHysteresisC = DefaultTemperatureHysteresisC,
            int probeIntervalMs = DefaultProbeIntervalMs,
            Guid? id = null,
            TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(sensor);
        ArgumentNullException.ThrowIfNull(fans);
        ArgumentNullException.ThrowIfNull(points);

        name = name?.Trim() ?? string.Empty;
        if (name.Length == 0)
            throw new ArgumentException("A fan curve needs a name.", nameof(name));

        if (name.Length > MaxNameLength)
            throw new ArgumentException($"Fan curve names can be at most {MaxNameLength} characters.", nameof(name));

        if (temperatureHysteresisC is not (>= 0f and <= MaximumTemperatureHysteresisC))
            throw new ArgumentOutOfRangeException(nameof(temperatureHysteresisC), $"Temperature hysteresis must be between 0 and {MaximumTemperatureHysteresisC} °C.");

        if (probeIntervalMs is < MinimumProbeIntervalMs or > MaximumProbeIntervalMs)
            throw new ArgumentOutOfRangeException(nameof(probeIntervalMs), $"Probe interval must be between {MinimumProbeIntervalMs} and {MaximumProbeIntervalMs} milliseconds.");

        var fanList = fans.ToArray();
        if (fanList.Any(fan => fan is null))
            throw new ArgumentException("Fans cannot contain null.", nameof(fans));

        if (fanList.DistinctBy(fan => fan.Id, StringComparer.OrdinalIgnoreCase).Count() != fanList.Length)
            throw new ArgumentException("A fan can appear only once in a curve.", nameof(fans));

        Id = id ?? Guid.NewGuid();
        IdString = Id.ToString();
        Name = name;
        Sensor = sensor;
        Fans = fanList;
        TemperatureHysteresisC = temperatureHysteresisC;
        ProbeIntervalMs = probeIntervalMs;
        this.time = time ?? TimeProvider.System;
        Points = NormalizePoints(points);
        if (Points.Count > MaxPoints)
            throw new ArgumentException($"A fan curve can have at most {MaxPoints} points.", nameof(points));
    }

    /// <summary>
    /// Returns a copy of this curve, with the same identity and settings, that drives <paramref name="fans"/> instead.
    /// </summary>
    public FanCurve WithFans(IEnumerable<FanDevice> fans) =>
        new(Name, Sensor, fans, Points, TemperatureHysteresisC, ProbeIntervalMs, Id, time);

    /// <summary>
    /// Reads the sensor when a probe is due and sets <see cref="TargetPercentage"/> to the curve's value at the
    /// temperature. Within <see cref="TemperatureHysteresisC"/> of the temperature the target was set at, the target
    /// stays.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel the sensor refresh.</param>
    /// <returns>A task that completes when the target is up to date.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the sensor gave no reading.</exception>
    public ValueTask UpdateTargetAsync(CancellationToken cancellationToken = default) =>
        UpdateTargetAsync(refreshSensor: true, cancellationToken);

    /// <summary>
    /// Updates <see cref="TargetPercentage"/> when a probe is due, optionally skipping <see cref="TemperatureSensor.Refresh"/>
    /// when the caller just refreshed every sensor in the same tick.
    /// </summary>
    public async ValueTask UpdateTargetAsync(bool refreshSensor, CancellationToken cancellationToken = default)
    {
        if (!IsProbeDue)
            return;

        var probeTimestamp = time.GetTimestamp();
        if (refreshSensor)
            await Sensor.Refresh(cancellationToken).ConfigureAwait(false);
        Interlocked.Exchange(ref lastProbeTimestamp, probeTimestamp);

        if (Sensor.CurrentTemperature is not { } currentTemperature)
            throw new InvalidOperationException("Cannot apply fan curve because sensor temperature is unavailable.");

        // Hysteresis only holds a target the fans follow; after a reset, the first reading sets it.
        if (TargetTemperatureC is { } targetTemperature
            && MathF.Abs(currentTemperature - targetTemperature) < TemperatureHysteresisC)
        {
            return;
        }

        TargetTemperatureC = currentTemperature;
        TargetPercentage = Evaluate(currentTemperature);
    }

    /// <summary>
    /// Forgets the target, once the fans were handed back to their firmware. The next
    /// <see cref="UpdateTargetAsync"/> reads the sensor at once and sets the target from the reading, whatever the
    /// hysteresis.
    /// </summary>
    public void Reset()
    {
        TargetPercentage = null;
        TargetTemperatureC = null;
        Interlocked.Exchange(ref lastProbeTimestamp, NeverProbed);
    }

    /// <summary>
    /// Gets the curve's value at <paramref name="temperatureC"/>, in percent: linear between points, flat before the
    /// first point and after the last.
    /// </summary>
    public float Evaluate(float temperatureC) => Evaluate(Points, temperatureC);

    private static float Evaluate(IReadOnlyList<(float TemperatureC, int Percentage)> points, float temperatureC)
    {
        if (temperatureC <= points[0].TemperatureC)
            return points[0].Percentage;

        if (temperatureC >= points[^1].TemperatureC)
            return points[^1].Percentage;

        for (var index = 1; index < points.Count; index++)
        {
            var upperPoint = points[index];
            if (temperatureC > upperPoint.TemperatureC)
                continue;

            var lowerPoint = points[index - 1];
            var ratio = (temperatureC - lowerPoint.TemperatureC) / (upperPoint.TemperatureC - lowerPoint.TemperatureC);

            return lowerPoint.Percentage + ((upperPoint.Percentage - lowerPoint.Percentage) * ratio);
        }

        return points[^1].Percentage;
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

    /// <summary>
    /// Brings points within <see cref="MaxPoints"/>, for a curve saved before there was a limit. It keeps the first and the
    /// last, then adds the point farthest from the curve so far, until the curve is full.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when the points are not valid, whatever their number.</exception>
    public static IReadOnlyList<(float TemperatureC, int Percentage)> ReducePoints(
            IEnumerable<(float TemperatureC, int Percentage)> points)
    {
        var all = NormalizePoints(points);
        if (all.Count <= MaxPoints)
            return all;

        (float TemperatureC, int Percentage)[] kept = [all[0], all[^1]];
        while (kept.Length < MaxPoints)
        {
            var farthest = all.Where(point => !kept.Contains(point)).MaxBy(point => MathF.Abs(point.Percentage - Evaluate(kept, point.TemperatureC)));
            kept = [.. kept.Append(farthest).OrderBy(point => point.TemperatureC)];
        }

        return kept;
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

        if (normalized.Any(point => !float.IsFinite(point.TemperatureC)))
            throw new ArgumentException("Fan curve temperatures must be finite.", nameof(points));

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
}
