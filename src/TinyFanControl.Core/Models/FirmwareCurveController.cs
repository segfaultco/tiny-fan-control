namespace TinyFanControl.Core.Models;

/// <summary>
/// A fan whose firmware runs a fan table on its own, such as a Legion's or a ROG Ally's: the host uploads the table
/// once, and the firmware reads the temperature and sets the speed from then on.
/// </summary>
public sealed class FirmwareCurveController : FanController
{
    /// <param name="id">Unique controller identifier.</param>
    /// <param name="shape">The table the firmware takes: its temperature steps and output limits.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> is null, empty, or whitespace.</exception>
    public FirmwareCurveController(string id, FirmwareCurveShape shape)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(shape);
        Shape = shape;
    }

    public FirmwareCurveShape Shape { get; }

    /// <summary>
    /// Gets the hardware-specific delegate that uploads a table.
    /// </summary>
    public Func<FirmwareCurveTable, CancellationToken, Task> UploadHandler { get; init; } = Unsupported;

    /// <summary>
    /// Gets the hardware-specific delegate that reads back the table the firmware runs, or <see langword="null"/> when
    /// the hardware can't tell.
    /// </summary>
    public Func<CancellationToken, ValueTask<FirmwareCurveTable>>? ReadBackHandler { get; init; }

    /// <summary>
    /// Gets the table last uploaded and verified, or <see langword="null"/> since the fan was released.
    /// </summary>
    public FirmwareCurveTable? UploadedTable { get; private set; }

    /// <summary>
    /// Uploads a table through <see cref="UploadHandler"/>, then reads it back, when the hardware can, to check that
    /// the firmware took it.
    /// </summary>
    /// <param name="table">A table that fits <see cref="Shape"/>.</param>
    /// <param name="cancellationToken">A token used to cancel the upload.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="table"/> doesn't fit <see cref="Shape"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the controller is not acquired, or the firmware runs a different table than the one uploaded.
    /// </exception>
    public async Task UploadAsync(FirmwareCurveTable table, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        Shape.ThrowUnlessFits(table, nameof(table));
        ThrowUnlessAcquired();

        await UploadHandler(table, cancellationToken).ConfigureAwait(false);

        if (ReadBackHandler is not null && !table.Equals(await ReadBackHandler(cancellationToken).ConfigureAwait(false)))
            throw new InvalidOperationException($"The firmware of fan controller '{Id}' runs a different table than the one uploaded.");

        UploadedTable = table;
    }

    private protected override Task DriveToMaximumAsync(CancellationToken cancellationToken) =>
        UploadHandler(Shape.Flat(Shape.MaxPercent), cancellationToken);

    private protected override void ForgetOutput() => UploadedTable = null;
}

/// <summary>
/// The fan table a firmware takes: one output per fixed temperature step, within output limits.
/// </summary>
public sealed class FirmwareCurveShape
{
    /// <param name="temperaturesC">The temperature steps, in °C, strictly rising; at least two.</param>
    /// <param name="minPercent">The lowest output allowed at every step, in percent; see <see cref="MinPercents"/>.</param>
    /// <param name="maxPercent">The highest output the firmware accepts at any step, in percent.</param>
    /// <param name="sensorId">
    /// The device id of the sensor the firmware reads, or <see langword="null"/> when the hardware doesn't say.
    /// </param>
    /// <exception cref="ArgumentException">Thrown when the steps are fewer than two, not finite, or not strictly rising.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the limits fall outside 0–100 % or are out of order.</exception>
    public FirmwareCurveShape(IEnumerable<float> temperaturesC, int minPercent = 0, int maxPercent = 100, string? sensorId = null)
    {
        ArgumentNullException.ThrowIfNull(temperaturesC);

        var steps = temperaturesC.ToArray();
        if (steps.Length < 2)
            throw new ArgumentException("A firmware fan table needs at least two temperature steps.", nameof(temperaturesC));

        for (var index = 0; index < steps.Length; index++)
        {
            if (!float.IsFinite(steps[index]) || (index > 0 && steps[index] <= steps[index - 1]))
                throw new ArgumentException("Temperature steps must be finite and strictly rising.", nameof(temperaturesC));
        }

        if (minPercent < 0 || maxPercent > 100 || minPercent > maxPercent)
            throw new ArgumentOutOfRangeException(nameof(minPercent), "Output limits must satisfy 0 <= minimum <= maximum <= 100.");

        TemperaturesC = steps;
        MaxPercent = maxPercent;
        MinPercents = Enumerable.Repeat(minPercent, steps.Length).ToArray();
        SensorId = sensorId;
    }

    /// <summary>Gets the temperature steps, in °C, strictly rising.</summary>
    public IReadOnlyList<float> TemperaturesC { get; }

    /// <summary>Gets the lowest output allowed at any step, in percent: the first step's.</summary>
    public int MinPercent => MinPercents[0];

    /// <summary>
    /// Gets the lowest output allowed at each step, in percent. It never falls as the temperature rises: a hot machine
    /// needs more air than a cool one.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when there is not one per step, or they fall or pass <see cref="MaxPercent"/>.</exception>
    public IReadOnlyList<int> MinPercents
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Count != TemperaturesC.Count)
                throw new ArgumentException($"One minimum is needed per temperature step ({TemperaturesC.Count}).", nameof(value));

            for (var index = 0; index < value.Count; index++)
            {
                if (value[index] < 0 || value[index] > MaxPercent || (index > 0 && value[index] < value[index - 1]))
                    throw new ArgumentException($"Minimums must stay within 0–{MaxPercent} % and never fall.", nameof(value));
            }

            field = value;
        }
    }

    public int MaxPercent { get; }

    /// <summary>Gets the device id of the sensor the firmware reads, or <see langword="null"/> when the hardware doesn't say.</summary>
    public string? SensorId { get; }

    /// <summary>
    /// Fits a free-form curve to this shape: the curve's output at each temperature step, clamped to the limits,
    /// rounded to whole percent, and raised where needed so that it never falls as the temperature rises.
    /// </summary>
    /// <remarks>
    /// The firmware only sees the steps, so the table is what the fan will actually run, and what clients show. A
    /// curve that already rises keeps its own values, endpoints included; one that dips is flattened over the dip,
    /// since a fan that slows down as it gets hotter is never what a fan table should do.
    /// </remarks>
    public FirmwareCurveTable Resample(FanCurve curve)
    {
        ArgumentNullException.ThrowIfNull(curve);

        var percentages = new int[TemperaturesC.Count];
        for (var index = 0; index < percentages.Length; index++)
        {
            var percent = (int)MathF.Round(curve.Evaluate(TemperaturesC[index]), MidpointRounding.AwayFromZero);
            percent = Math.Clamp(percent, MinPercents[index], MaxPercent);
            percentages[index] = index == 0 ? percent : Math.Max(percent, percentages[index - 1]);
        }

        return new FirmwareCurveTable(percentages);
    }

    /// <summary>Gets a table with the same output at every step.</summary>
    internal FirmwareCurveTable Flat(int percent) => new(Enumerable.Repeat(percent, TemperaturesC.Count));

    internal void ThrowUnlessFits(FirmwareCurveTable table, string parameterName)
    {
        if (table.Percentages.Count != TemperaturesC.Count)
            throw new ArgumentException($"The table needs one output per temperature step ({TemperaturesC.Count}).", parameterName);

        for (var index = 0; index < table.Percentages.Count; index++)
        {
            var percent = table.Percentages[index];
            if (percent < MinPercents[index] || percent > MaxPercent || (index > 0 && percent < table.Percentages[index - 1]))
                throw new ArgumentException($"Table outputs must stay within each step's minimum and {MaxPercent} %, and never fall.", parameterName);
        }
    }
}

/// <summary>
/// A fan table for a firmware: the output at each of its shape's temperature steps, in whole percent.
/// </summary>
/// <remarks>Two tables are equal when they hold the same outputs in the same order.</remarks>
public sealed class FirmwareCurveTable : IEquatable<FirmwareCurveTable>
{
    private readonly int[] percentages;

    public FirmwareCurveTable(IEnumerable<int> percentages)
    {
        ArgumentNullException.ThrowIfNull(percentages);
        this.percentages = percentages.ToArray();
    }

    /// <summary>Gets the output at each temperature step, in percent.</summary>
    public IReadOnlyList<int> Percentages => percentages;

    public bool Equals(FirmwareCurveTable? other) =>
        other is not null && percentages.AsSpan().SequenceEqual(other.percentages);

    public override bool Equals(object? obj) => Equals(obj as FirmwareCurveTable);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var percent in percentages)
        {
            hash.Add(percent);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => string.Join(" ", percentages);
}
