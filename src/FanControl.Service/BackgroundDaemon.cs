using System.Diagnostics;
using FanControl.App;
using FanControl.Core.Diagnostics;

namespace FanControl.Service;

/// <summary>Opens the app, runs its ticks, and hands every fan back when the service stops.</summary>
/// <remarks>
/// When it can't go on, because a tick hangs or fails in a way nobody below expected, it ends the process and Windows starts
/// the service again. A new process takes over the fans in whatever state it finds them, so nothing else needs to recover.
/// </remarks>
public sealed class BackgroundDaemon(
    IFanControlApp app,
    ClientActivity clientActivity,
    ILogger<BackgroundDaemon> logger) : BackgroundService
{
    internal static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(2);

    /// <summary>A third of how long a tick may take, or opening the hardware, which is slow while Windows starts.</summary>
    internal TimeSpan WatchdogPeriod { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Ends the process. Not through the host: that reports a service that stopped, and Windows doesn't start it again.
    /// </summary>
    internal Action<string, Exception?> FailFast { get; init; } = Environment.FailFast;

    /// <summary>Whether the last tick had a curve fail, so that one that keeps failing is logged once.</summary>
    private bool curvesFailing;

    private IFanControlApp App { get; } = app ?? throw new ArgumentNullException(nameof(app));
    private ILogger<BackgroundDaemon> Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));
    private ClientActivity ClientActivity { get; } = clientActivity ?? throw new ArgumentNullException(nameof(clientActivity));

    private bool IsDiscovering => App.Discovery?.State is DiscoveryState.Discovering or DiscoveryState.Testing;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            FailFast("The fan control service failed.", exception);
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        Logger.LogInformation("Fan control service starting with interval {Interval}.", TickInterval);

        using var watchdog = new Watchdog(WatchdogPeriod, () => FailFast("The fan control service hangs.", null));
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

            PeriodicTimer? timer = null;
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    var readEverything = ClientActivity.IsWatched || IsDiscovering;
                    var customDelay = readEverything ? null : App.NextUnwatchedTickDelay;

                    if (customDelay is { } delay)
                    {
                        // Dispose the 2s PeriodicTimer while waiting on a custom delay or sleeping indefinitely so its OS timer never fires.
                        timer?.Dispose();
                        timer = null;

                        // Drain any stale wake signal before sleeping, then recheck conditions so no wake is lost.
                        while (wakeSignal.Wait(0)) { }

                        readEverything = ClientActivity.IsWatched || IsDiscovering;
                        delay = readEverything ? TimeSpan.Zero : App.NextUnwatchedTickDelay ?? TimeSpan.Zero;
                        if (delay != TimeSpan.Zero)
                        {
                            watchdog.Pause();
                            await WaitForWakeOrDelayAsync(wakeSignal, delay, stoppingToken).ConfigureAwait(false);
                            watchdog.Feed();
                        }
                    }
                    else
                    {
                        timer ??= new PeriodicTimer(TickInterval);
                        if (!await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                            break;

                        watchdog.Feed();
                    }

                    // Fan RPMs and unbound sensors are only shown to clients. Reading them anyway wakes hardware every
                    // tick, e.g. a sleeping laptop dGPU for each GPU temperature query. With nobody watching, read only
                    // the sensors the curves need. Discovery reads the CPU's temperatures as they are, so they are read for it.
                    await TickAsync(readEverything: ClientActivity.IsWatched || IsDiscovering, stoppingToken).ConfigureAwait(false);
                }
            }
            finally
            {
                timer?.Dispose();
            }
        }
        finally
        {
            App.WakeRequested -= Wake;
            ClientActivity.Watched -= Wake;
            await App.StopAsync(CancellationToken.None).ConfigureAwait(false);
            Logger.LogInformation("Fan control service stopped.");
        }
    }

    private static async Task WaitForWakeOrDelayAsync(SemaphoreSlim wakeSignal, TimeSpan delay, CancellationToken stoppingToken)
    {
        if (delay == Timeout.InfiniteTimeSpan)
        {
            await wakeSignal.WaitAsync(stoppingToken).ConfigureAwait(false);
            return;
        }

        await wakeSignal.WaitAsync(delay, stoppingToken).ConfigureAwait(false);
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

        FanControlMetrics.TickDuration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }
}
