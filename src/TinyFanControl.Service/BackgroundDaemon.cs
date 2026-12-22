using System.Diagnostics;
using TinyFanControl.App;
using TinyFanControl.Core.Diagnostics;
using TinyFanControl.Core.Models;

namespace TinyFanControl.Service;

/// <summary>Opens the app, runs its ticks, and hands every fan back when the service stops.</summary>
/// <remarks>
/// When it can't go on, because a tick hangs or fails in a way nobody below expected, it ends the process and Windows starts
/// the service again. A new process takes over the fans in whatever state it finds them, so nothing else needs to recover.
/// </remarks>
public sealed class BackgroundDaemon(
    ITinyFanControlApp app,
    ClientActivity clientActivity,
    ILogger<BackgroundDaemon> logger) : BackgroundService
{
    /// <summary>How often every reading is refreshed while a client watches. The curves set the pace of the other ticks.</summary>
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

    /// <summary>The shortest wait between two ticks, for curves at different intervals that come due moments apart.</summary>
    internal static readonly TimeSpan MinimumTickInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// How far off, as a fraction of the delay, the timer may fire and still be left alone. With how late
    /// <see cref="CoalescingTime"/> may fire, and the 16 ms that Windows timers fire early, less than the part of its
    /// interval by which a curve may be probed early.
    /// </summary>
    private const double TimerTolerance = 1 - FanCurve.DueFraction - 0.02 - CoalescingTime.Window;

    /// <summary>When every reading was last refreshed.</summary>
    private long refreshedTimestamp;

    /// <summary>A third of how long a tick may take, or opening the hardware, which is slow while Windows starts.</summary>
    internal TimeSpan WatchdogPeriod { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Ends the process. Not through the host: that reports a service that stopped, and Windows doesn't start it again.
    /// </summary>
    internal Action<string, Exception?> FailFast { get; init; } = Environment.FailFast;

    /// <summary>Whether the last tick had a curve fail, so that one that keeps failing is logged once.</summary>
    private bool curvesFailing;

    private ITinyFanControlApp App { get; } = app ?? throw new ArgumentNullException(nameof(app));
    private ILogger<BackgroundDaemon> Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));
    private ClientActivity ClientActivity { get; } = clientActivity ?? throw new ArgumentNullException(nameof(clientActivity));

    private bool IsDiscovering => App.Discovery?.State is DiscoveryState.Discovering or DiscoveryState.Testing;

    /// <summary>
    /// Whether anyone needs the readings no curve does. Fan RPMs and unbound sensors are only shown to clients, and reading
    /// them wakes hardware, e.g. a sleeping laptop dGPU for each GPU temperature query. Discovery reads the CPU's
    /// temperatures as they are, so they are read for it.
    /// </summary>
    private bool NeedsEveryReading => ClientActivity.IsWatched || IsDiscovering;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            FailFast("The TinyFanControl service failed.", exception);
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        Logger.LogInformation("TinyFanControl service starting.");

        using var watchdog = new Watchdog(WatchdogPeriod, () => FailFast("The TinyFanControl service hangs.", null));
        using var wakeSignal = new SemaphoreSlim(0, 1);

        void Wake()
        {
            if (wakeSignal.CurrentCount == 0)
            {
                try
                {
                    wakeSignal.Release();
                }
                catch (SemaphoreFullException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        App.WakeRequested += Wake;
        ClientActivity.Watched += Wake;
        try
        {
            await App.InitAsync(stoppingToken).ConfigureAwait(false);
            watchdog.Feed();
            await TickAsync(readEverything: true, stoppingToken).ConfigureAwait(false);
            await RunLoopAsync(watchdog, wakeSignal, stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            App.WakeRequested -= Wake;
            ClientActivity.Watched -= Wake;
            await App.StopAsync(CancellationToken.None).ConfigureAwait(false);
            Logger.LogInformation("TinyFanControl service stopped.");
        }
    }

    private async Task RunLoopAsync(Watchdog watchdog, SemaphoreSlim wakeSignal, CancellationToken stoppingToken)
    {
        PeriodicTimer? timer = null;
        var firedTimestamp = 0L;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var delay = NextTickDelay();
                if (delay > RefreshInterval)
                {
                    // A long wait can be woken. Without the timer, whose OS timer would fire meanwhile.
                    timer?.Dispose();
                    timer = null;

                    await SleepAsync(watchdog, wakeSignal, stoppingToken).ConfigureAwait(false);
                }
                else
                {
                    // Waiting on one timer allocates nothing. It is left alone while it fires at about the right time
                    // anyway, as with curves that all probe as often: setting it again costs a second wakeup.
                    if (timer is null)
                        timer = new PeriodicTimer(delay, CoalescingTime.Instance);
                    else if ((timer.Period - Stopwatch.GetElapsedTime(firedTimestamp) - delay).Duration() > delay * TimerTolerance)
                        timer.Period = delay;

                    if (!await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                        break;

                    firedTimestamp = Stopwatch.GetTimestamp();
                    watchdog.Feed();
                }

                await TickAsync(readEverything: NeedsEveryReading && UntilRefresh() == TimeSpan.Zero, stoppingToken).ConfigureAwait(false);
            }
        }
        finally
        {
            timer?.Dispose();
        }
    }

    /// <summary>
    /// How long until the first curve is due, or the readings a client watches; <see cref="TimeSpan.MaxValue"/> when nothing
    /// is until something wakes the daemon.
    /// </summary>
    private TimeSpan NextTickDelay()
    {
        var delay = App.NextTickDelay;
        if (NeedsEveryReading && UntilRefresh() is var refresh && refresh < delay)
            delay = refresh;

        return delay < MinimumTickInterval ? MinimumTickInterval : delay;
    }

    /// <summary>
    /// How long until every reading is due to be refreshed. Like a curve's probe, it is due a little early, because timers
    /// fire early.
    /// </summary>
    private TimeSpan UntilRefresh()
    {
        var elapsed = Stopwatch.GetElapsedTime(refreshedTimestamp);
        return elapsed >= RefreshInterval * FanCurve.DueFraction ? TimeSpan.Zero : RefreshInterval - elapsed;
    }

    private async Task SleepAsync(Watchdog watchdog, SemaphoreSlim wakeSignal, CancellationToken stoppingToken)
    {
        // Drain any stale wake signal before sleeping, then recheck conditions so no wake is lost.
        while (wakeSignal.Wait(0)) { }

        var delay = NextTickDelay();
        if (delay <= RefreshInterval)
            return;

        watchdog.Pause();
        if (delay == TimeSpan.MaxValue)
            await wakeSignal.WaitAsync(stoppingToken).ConfigureAwait(false);
        else
            await wakeSignal.WaitAsync(delay, stoppingToken).ConfigureAwait(false); // CoalescingTime's timer would wake a thread more.
        watchdog.Feed();
    }

    /// <summary>
    /// Runs one tick. A curve that fails has already handed its fans back to their firmware, and the next tick tries
    /// again. Any other failure releases every fan and ends the process.
    /// </summary>
    private async Task TickAsync(bool readEverything, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            await (readEverything ? App.RefreshAsync(cancellationToken) : App.ApplyCurvesAsync(cancellationToken)).ConfigureAwait(false);
            if (curvesFailing)
                Logger.LogInformation("Every fan curve works again.");

            curvesFailing = false;
        }
        catch (FanCurvesFailedException exception)
        {
            if (!curvesFailing)
                Logger.LogWarning(exception, "A fan curve failed; its fans are under firmware control until it recovers.");

            curvesFailing = true;
        }

        // After the tick, so that how long the reading took doesn't change the delay to the next one.
        if (readEverything)
            refreshedTimestamp = Stopwatch.GetTimestamp();

        TinyFanControlMetrics.TickDuration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }
}
