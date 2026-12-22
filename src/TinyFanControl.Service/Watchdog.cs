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
    private readonly ITimer timer;
    private int unfed;

    public Watchdog(TimeSpan period, Action bark)
    {
        this.period = period;
        // .NET's own timer leaves the one in Windows set when it is fed or paused, which then wakes the service for nothing.
        timer = CoalescingTime.Instance.CreateTimer(
            _ =>
            {
                if (Interlocked.Increment(ref unfed) == Patience)
                    bark();
            },
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
        Feed();
    }

    public void Feed()
    {
        Interlocked.Exchange(ref unfed, 0);
        timer.Change(period, period);
    }

    /// <summary>Disarms the timer while the daemon sleeps longer than a tick on purpose: nothing is due and nobody watches.</summary>
    public void Pause()
    {
        Interlocked.Exchange(ref unfed, 0);
        timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Dispose() => timer.Dispose();
}
