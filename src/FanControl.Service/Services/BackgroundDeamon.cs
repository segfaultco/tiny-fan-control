using System.Diagnostics;
using FanControl.App.Abstractions;
using FanControl.Core.Diagnostics;

namespace FanControl.Service;

public sealed class BackgroundDeamon(
    IFanControlApp app,
    ClientActivity clientActivity,
    ILogger<BackgroundDeamon> logger) : BackgroundService
{
    private const int DefaultRefreshIntervalMs = 2000;

    private IFanControlApp App { get; } = app ?? throw new ArgumentNullException(nameof(app));
    private ILogger<BackgroundDeamon> Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));
    private ClientActivity ClientActivity { get; } = clientActivity ?? throw new ArgumentNullException(nameof(clientActivity));
    private int RefreshIntervalMs { get; } = DefaultRefreshIntervalMs;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(RefreshIntervalMs);

        Logger.LogInformation("Fan control service starting with interval {IntervalMs}ms.", RefreshIntervalMs);

        try
        {
            await App.InitAsync(stoppingToken).ConfigureAwait(false);
            await TickAsync(readEverything: true, stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(interval);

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
    /// Runs one tick. A curve that fails has already handed its fans back to their firmware, so the failure is
    /// logged and the next tick tries again. Any other failure stops the service, and stopping releases every fan.
    /// </summary>
    private async Task TickAsync(bool readEverything, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            await (readEverything ? App.RefreshAsync(cancellationToken) : App.ApplyCurvesAsync(cancellationToken)).ConfigureAwait(false);
        }
        catch (FanCurvesFailedException exception)
        {
            Logger.LogWarning(exception, "A fan curve failed; its fans are under firmware control until it recovers.");
        }

        FanControlMetrics.TickDuration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }
}
