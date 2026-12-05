using FanControl.App.Abstractions;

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
            await App.RefreshAsync(stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(interval);

            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                // Fan RPMs and unbound sensors are only shown to clients. Reading them anyway wakes hardware every
                // tick, e.g. a sleeping laptop dGPU for each GPU temperature query. With nobody watching, read only
                // the sensors the curves need.
                if (ClientActivity.IsWatched)
                {
                    await App.RefreshAsync(stoppingToken).ConfigureAwait(false);
                }
                else
                {
                    await App.ApplyCurvesAsync(stoppingToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            await App.StopAsync(CancellationToken.None).ConfigureAwait(false);
            Logger.LogInformation("Fan control service stopped.");
        }
    }
}
