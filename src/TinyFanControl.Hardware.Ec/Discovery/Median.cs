namespace TinyFanControl.Hardware.Ec.Discovery;

/// <summary>
/// Medians, which discovery takes wherever one read may be off: now and then a read gets a byte meant for Windows' own
/// driver, and a median lets it pass unnoticed where a mean or a single read would not.
/// </summary>
internal static class Median
{
    /// <summary>The middle value; of an even count, the higher of the two. Throws when there are none.</summary>
    public static double Of(IEnumerable<double> values)
    {
        var ordered = values.Order().ToArray();
        return ordered.Length == 0
            ? throw new ArgumentException("A median needs at least one value.", nameof(values))
            : ordered[ordered.Length / 2];
    }

    public static double Of(double first, double second, double third) =>
        Math.Max(Math.Min(first, second), Math.Min(Math.Max(first, second), third));
}
