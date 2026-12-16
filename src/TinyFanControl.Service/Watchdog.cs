namespace TinyFanControl.Service;

/// <summary>Barks, once, when nobody feeds it for three periods in a row.</summary>
/// <remarks>
/// Three, so that it doesn't bark at a machine that wakes up: a sleep, however long, counts as one. While it is fed more
/// often than once a period its timer never fires, so it wakes nothing up.
/// </remarks>
internal sealed class Watchdog : IDisposable
{
    private const int Patience = 3;

    private readonly TimeSpan period;
    private readonly Timer timer;
    private int unfed;

    public Watchdog(TimeSpan period, Action bark)
    {
        this.period = period;
        timer = new Timer(_ =>
        {
            if (Interlocked.Increment(ref unfed) == Patience)
                bark();
        });
        Feed();
    }

    public void Feed()
    {
        Interlocked.Exchange(ref unfed, 0);
        timer.Change(period, period);
    }

    /// <summary>Disarms the timer while the daemon sleeps intentionally (no active curves and no watchers).</summary>
    public void Pause()
    {
        Interlocked.Exchange(ref unfed, 0);
        timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Dispose() => timer.Dispose();
}
