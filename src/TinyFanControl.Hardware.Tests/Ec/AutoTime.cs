namespace TinyFanControl.Hardware.Tests.Ec;

/// <summary>A clock that moves itself: each wait completes at once, after the clock moved by its length.</summary>
internal sealed class AutoTime : TimeProvider
{
    private long now;

    public TimeSpan Elapsed => TimeSpan.FromSeconds(Interlocked.Read(ref now) / (double)TimestampFrequency);

    public override long GetTimestamp() => Interlocked.Read(ref now);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        new Timer(this, callback, state, dueTime);

    private void Advance(TimeSpan by) => Interlocked.Add(ref now, (long)(by.TotalSeconds * TimestampFrequency));

    private sealed class Timer : ITimer
    {
        private volatile bool disposed;

        public Timer(AutoTime time, TimerCallback callback, object? state, TimeSpan dueTime)
        {
            if (dueTime == Timeout.InfiniteTimeSpan)
                return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (disposed)
                    return;

                time.Advance(dueTime);
                callback(state);
            });
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose() => disposed = true;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
