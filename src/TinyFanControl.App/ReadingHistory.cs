namespace TinyFanControl.App;

/// <summary>
/// The last 30 s of what the ticks read for the curves: each curve's sensor and the speeds of its fans. A client that
/// opens sees how the temperatures went instead of starting blank; the speeds are mostly read while one watches, and so is
/// the sensor of a curve that only the fans' own firmware runs.
/// </summary>
/// <remarks>
/// Time is cut into slots, however often the curves tick. A reading goes into the slot it was taken in, replacing any
/// taken earlier in the same slot, and a slot nothing was read in stays empty, so an extra read or a skipped tick never
/// stretches the time axis. Thread-safe: ticks record while clients read.
/// </remarks>
public sealed class ReadingHistory(TimeProvider? time = null)
{
    /// <summary>How long a slot lasts: as long as the service takes to read everything again while a client watches.</summary>
    public const int SlotMs = 2000;

    /// <summary>How many slots are kept: 30 s.</summary>
    public const int Length = 15;

    private readonly TimeProvider time = time ?? TimeProvider.System;
    private readonly long origin = (time ?? TimeProvider.System).GetTimestamp();
    private readonly Dictionary<string, (long Slot, float? Value)[]> rings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock gate = new();

    /// <summary>The latest slot anything was recorded in, or -1.</summary>
    private long lastRecorded = -1;

    /// <summary>Records what a device read now; null when it gave nothing.</summary>
    public void Record(string deviceId, float? value)
    {
        ArgumentNullException.ThrowIfNull(deviceId);

        var slot = CurrentSlot();
        lock (gate)
        {
            if (!rings.TryGetValue(deviceId, out var ring))
            {
                rings[deviceId] = ring = new (long, float?)[Length];
                Array.Fill(ring, (-1L, null));
            }

            ring[slot % Length] = (slot, value);
            lastRecorded = Math.Max(lastRecorded, slot);
        }
    }

    /// <summary>
    /// The device's readings over the last 30 s, oldest first, one a slot and null where none was read; empty when it
    /// read nothing in that time.
    /// </summary>
    /// <remarks>
    /// Ends at the last slot the ticks recorded while they keep up, so a client asking just after a new slot began
    /// doesn't see its newest reading missing. Once they stop, e.g. while the machine sleeps, the slots run on empty.
    /// </remarks>
    public float?[] Recent(string deviceId)
    {
        ArgumentNullException.ThrowIfNull(deviceId);

        var now = CurrentSlot();
        lock (gate)
        {
            if (!rings.TryGetValue(deviceId, out var ring)) return [];

            var end = now - lastRecorded <= 1 ? lastRecorded : now;
            var recent = new float?[Length];
            var any = false;
            for (var i = 0; i < Length; i++)
            {
                var slot = end - (Length - 1) + i;
                if (slot < 0) continue;

                var (recorded, value) = ring[slot % Length];
                if (recorded != slot) continue;

                recent[i] = value;
                any |= value is not null;
            }

            return any ? recent : [];
        }
    }

    private long CurrentSlot() => (long)(time.GetElapsedTime(origin).TotalMilliseconds / SlotMs);
}
