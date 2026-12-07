using System.Diagnostics;
using FanControl.App;
using FanControl.Core.Diagnostics;

namespace FanControl.Service;

public sealed class BackgroundDaemon(
    IFanControlApp app,
    ClientActivity clientActivity,
    ILogger<BackgroundDaemon> logger) : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(2);

    /// <summary>Whether the last tick had a curve fail, so that one that keeps failing is logged once.</summary>
    private bool curvesFailing;

    private IFanControlApp App { get; } = app ?? throw new ArgumentNullException(nameof(app));
    private ILogger<BackgroundDaemon> Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));
    private ClientActivity ClientActivity { get; } = clientActivity ?? throw new ArgumentNullException(nameof(clientActivity));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Logger.LogInformation("Fan control service starting with interval {Interval}.", TickInterval);

        try
        {
            await App.InitAsync(stoppingToken).ConfigureAwait(false);
            await TickAsync(readEverything: true, stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(TickInterval);

            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                // Fan RPMs and unbound sensors are only shown to clients. Reading them anyway wakes hardware every
                // tick, e.g. a sleeping laptop dGPU for each GPU temperature query. With nobody watching, read only
                // the sensors the curves need.
                await TickAsync(readEverything: ClientActivity.IsWatched, stoppingToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await App.StopAsync(CancellationToken.None).ConfigureAwait(false);
            Logger.LogInformation("Fan control service stopped.");
        }
    }

    /// <summary>
    /// Runs one tick. A curve that fails has already handed its fans back to their firmware, and the next tick tries
    /// again. Any other failure stops the service, and stopping releases every fan.
    /// </summary>
    private async Task TickAsync(bool readEverything, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            await (readEverything ? App.RefreshAsync(cancellationToken) : App.ApplyCurvesAsync(cancellationToken)).ConfigureAwait(false);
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
