using System.Diagnostics.Metrics;

namespace TinyFanControl.Core.Diagnostics;

/// <summary>What TinyFanControl measures about itself. Without a listener, recording costs next to nothing.</summary>
/// <remarks>Static rather than from an <see cref="IMeterFactory"/>: hardware backends are built without DI.</remarks>
public static class TinyFanControlMetrics
{
    private static readonly Meter Meter = new("TinyFanControl");

    /// <summary>
    /// Gets how often session updates read each chip, for backends that can only read a whole chip at once. Opening a
    /// session does not count.
    /// </summary>
    public static Counter<long> HardwareUpdates { get; } = Meter.CreateCounter<long>("tinyfancontrol.hardware.updates");

    /// <summary>Gets the count of curves that failed in a tick, so that their fans were handed back to their firmware.</summary>
    public static Counter<long> CurveFailures { get; } = Meter.CreateCounter<long>("tinyfancontrol.curve.failures");

    /// <summary>
    /// Gets the count of duties written again because the hardware reported another one, by controller: how often
    /// hardware loses a write without saying so.
    /// </summary>
    public static Counter<long> DutyRewrites { get; } = Meter.CreateCounter<long>("tinyfancontrol.duty.rewrites");

    /// <summary>Gets the durations of the daemon's ticks.</summary>
    public static Histogram<double> TickDuration { get; } = Meter.CreateHistogram<double>("tinyfancontrol.tick.duration", "ms");

    /// <summary>Counts one read of the chip <paramref name="hardwareId"/>.</summary>
    public static void RecordHardwareUpdate(string hardwareId) =>
        HardwareUpdates.Add(1, new KeyValuePair<string, object?>("hardware.id", hardwareId));

    /// <summary>Counts one duty written again to <paramref name="controllerId"/>.</summary>
    public static void RecordDutyRewrite(string controllerId) =>
        DutyRewrites.Add(1, new KeyValuePair<string, object?>("controller.id", controllerId));
}
