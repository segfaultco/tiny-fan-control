using System.Runtime.Versioning;
using System.ServiceProcess;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;

namespace TinyFanControl.Service;

/// <summary>
/// The Windows service host, subscribed to power events, which it hands to <see cref="PowerEvents"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PowerAwareServiceLifetime : WindowsServiceLifetime
{
    /// <summary>
    /// How long a suspend may hold the machine up. Windows doesn't wait much longer for a service before it sleeps
    /// anyway, and releasing a fan takes milliseconds.
    /// </summary>
    private static readonly TimeSpan SuspendBudget = TimeSpan.FromSeconds(2);

    private readonly PowerEvents powerEvents;

    public PowerAwareServiceLifetime(
        IHostEnvironment environment,
        IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory,
        IOptions<HostOptions> optionsAccessor,
        IOptions<WindowsServiceLifetimeOptions> windowsServiceOptionsAccessor,
        PowerEvents powerEvents)
        : base(environment, applicationLifetime, loggerFactory, optionsAccessor, windowsServiceOptionsAccessor)
    {
        this.powerEvents = powerEvents;
        CanHandlePowerEvent = true;
    }

    /// <remarks>
    /// Runs on the service control thread. A suspend must be done before the machine sleeps, so it is waited for;
    /// a resume is not, so the service stays responsive while the hardware wakes up.
    /// </remarks>
    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        var handled = powerEvents.HandleAsync(powerStatus);
        if (powerStatus is PowerBroadcastStatus.Suspend)
            handled.Wait(SuspendBudget);

        return true;
    }
}
