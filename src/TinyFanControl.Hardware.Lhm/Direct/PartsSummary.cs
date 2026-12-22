namespace TinyFanControl.Hardware.Lhm.Direct;

/// <summary>The highest and the mean temperature of a CPU's cores or CCDs, where LibreHardwareMonitor shows them.</summary>
internal sealed class PartsSummary(DirectReading[] parts, DirectReading? hottest, DirectReading? average)
{
    public IEnumerable<DirectReading> Readings => new[] { hottest, average }.OfType<DirectReading>();

    /// <summary>Gets whether the next read needs either, and so every part.</summary>
    public bool IsDue => hottest is { IsDue: true } || average is { IsDue: true };

    /// <summary>Takes both from the parts, which were all just read. One that gave nothing doesn't count.</summary>
    public void Update()
    {
        var highest = float.MinValue;
        var sum = 0f;
        var count = 0;
        foreach (var part in parts)
        {
            if (part.Value is not { } temperature)
                continue;

            highest = Math.Max(highest, temperature);
            sum += temperature;
            count++;
        }

        if (hottest is not null)
            hottest.Value = count > 0 ? highest : null;
        if (average is not null)
            average.Value = count > 0 ? sum / count : null;
    }
}
