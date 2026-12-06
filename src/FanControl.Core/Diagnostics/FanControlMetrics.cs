using System.Diagnostics.Metrics;

namespace FanControl.Core.Diagnostics;

/// <summary>What the fan control measures about itself. Without a listener, recording costs next to nothing.</summary>
/// <remarks>Static rather than from an <see cref="IMeterFactory"/>: hardware backends are built without DI.</remarks>
public static class FanControlMetrics
{
    public const string MeterName = "FanControl";

    private static readonly Meter Meter = new(MeterName);

    /// <summary>Gets the count of hardware reads by session updates, per chip or device group. Opening a session does not count.</summary>
    public static Counter<long> HardwareUpdates { get; } = Meter.CreateCounter<long>("fancontrol.hardware.updates");

    /// <summary>Gets the count of curves that failed in a tick, so that their fans were handed back to their firmware.</summary>
    public static Counter<long> CurveFailures { get; } = Meter.CreateCounter<long>("fancontrol.curve.failures");

    /// <summary>Gets the durations of the daemon's ticks.</summary>
    public static Histogram<double> TickDuration { get; } = Meter.CreateHistogram<double>("fancontrol.tick.duration", "ms");

    /// <summary>Counts one read of the chip or device group <paramref name="hardwareId"/>.</summary>
    public static void RecordHardwareUpdate(string hardwareId) =>
        HardwareUpdates.Add(1, new KeyValuePair<string, object?>("hardware.id", hardwareId));
}
