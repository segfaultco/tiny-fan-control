namespace TinyFanControl.App.Tests.Control;

/// <summary>
/// A clock that only moves when a test advances it, for dwell and timing checks. Advancing it fires the timers that
/// are due, so a delay on it ends only then.
/// </summary>
internal sealed class ManualTime : TimeProvider
{
    // Timers are made on the app's background run and fired from the test.
    private readonly Lock gate = new();
    private readonly List<ManualTimer> timers = [];
    private long now;

    /// <summary>Gets whether a timer waits for the clock to move, such as a delay on it.</summary>
    public bool HasPendingTimers
    {
        get
        {
            lock (gate) return timers.Any(timer => timer.Due is not null);
        }
    }

    public override long GetTimestamp()
    {
        lock (gate) return now;
    }

    public override DateTimeOffset GetUtcNow() =>
        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) + GetElapsedTime(0, GetTimestamp());

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, () => callback(state));
        timer.Change(dueTime, period);
        lock (gate) timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        ManualTimer[] due;
        lock (gate)
        {
            now += (long)(by.TotalSeconds * TimestampFrequency);
            due = [.. timers];
        }

        // Outside the lock: a callback may make or change a timer.
        foreach (var timer in due)
            timer.FireIfDue();
    }

    private sealed class ManualTimer(ManualTime time, Action fire) : ITimer
    {
        private TimeSpan period;

        public long? Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (time.gate)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : time.now + (long)(dueTime.TotalSeconds * time.TimestampFrequency);
                this.period = period;
            }

            return true;
        }

        public void FireIfDue()
        {
            lock (time.gate)
            {
                if (Due is not { } due || due > time.now)
                    return;

                Due = period > TimeSpan.Zero ? time.now + (long)(period.TotalSeconds * time.TimestampFrequency) : null;
            }

            fire();
        }

        public void Dispose()
        {
            lock (time.gate) Due = null;
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
