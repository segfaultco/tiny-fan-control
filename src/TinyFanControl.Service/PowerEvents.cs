using System.Runtime.Versioning;
using System.ServiceProcess;
using TinyFanControl.App;

namespace TinyFanControl.Service;

/// <summary>
/// Hands every fan back to its firmware before the machine sleeps and takes them over again once it wakes. Firmware
/// often resets on resume, so nothing written before the sleep can be trusted after it.
/// </summary>
/// <remarks>Failures are logged, never thrown: a power event has nobody to report them to.</remarks>
[SupportedOSPlatform("windows")]
public sealed class PowerEvents(ITinyFanControlApp app, ILogger<PowerEvents> logger)
{
    private ITinyFanControlApp App { get; } = app ?? throw new ArgumentNullException(nameof(app));
    private ILogger<PowerEvents> Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <summary>
    /// Handles a power event. Only a suspend and the automatic resume, which Windows sends on every wake, matter;
    /// the others complete at once.
    /// </summary>
    public async Task HandleAsync(PowerBroadcastStatus status)
    {
        try
        {
            switch (status)
            {
                case PowerBroadcastStatus.Suspend:
                    await App.SuspendAsync().ConfigureAwait(false);
                    Logger.LogInformation("Suspending: every fan is back under firmware control.");
                    break;

                case PowerBroadcastStatus.ResumeAutomatic:
                    await App.ResumeAsync().ConfigureAwait(false);
                    Logger.LogInformation("Resumed: the curves drive their fans again.");
                    break;
            }
        }
        catch (FanCurvesFailedException exception)
        {
            Logger.LogWarning(exception, "A fan curve failed on resume; its fans are under firmware control until it recovers.");
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Handling the power event {Status} failed.", status);
        }
    }
}
