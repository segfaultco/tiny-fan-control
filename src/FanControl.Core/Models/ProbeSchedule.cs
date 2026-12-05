using System.Diagnostics;

namespace FanControl.Core.Models;

/// <summary>
/// Decides when a throttled probe is due again.
/// </summary>
/// <remarks>
/// The daemon ticks with the same period as the default probe interval. Windows timers are quantized
/// (about 15.6 ms by default), so a tick often lands a few milliseconds before the full interval has elapsed.
/// A strict <c>elapsed &lt; interval</c> check skipped those ticks, and probes ran every other tick at irregular
/// moments. A probe is therefore due once 90% of the interval has elapsed: early ticks still count, and calls
/// well inside the interval are still throttled.
/// </remarks>
internal static class ProbeSchedule
{
    private const double DueFraction = 0.9;

    public static bool IsDue(long lastProbeTimestamp, long nowTimestamp, int probeIntervalMs) =>
        Stopwatch.GetElapsedTime(lastProbeTimestamp, nowTimestamp).TotalMilliseconds >= probeIntervalMs * DueFraction;
}
