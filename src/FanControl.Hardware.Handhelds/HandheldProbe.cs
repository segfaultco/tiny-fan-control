using FanControl.Core.Hardware;

namespace FanControl.Hardware.Handhelds;

internal static class HandheldProbe
{
    /// <summary>Probes for a handheld whose backend nobody has tested on the device yet.</summary>
    /// <param name="backendId">The backend's id, which its options are configured under.</param>
    /// <param name="device">What the device is called.</param>
    /// <param name="isDevice">Whether this machine is the device.</param>
    /// <param name="options">Whether the user accepted an untested backend.</param>
    /// <param name="open">Opens the device's firmware interface, or returns <see langword="null"/> when there is none.</param>
    public static BackendProbe Run(string backendId, string device, bool isDevice, HandheldOptions options, Func<IDisposable?> open)
    {
        if (!isDevice)
            return BackendProbe.Unsupported($"This machine is not a {device}.");

        if (!options.Experimental)
        {
            return BackendProbe.Experimental(
                $"Not tested on a {device} yet. To try it, set FanControl:Backends:{backendId}:{nameof(HandheldOptions.Experimental)} to true in the service's configuration.");
        }

        using var firmware = open();
        return firmware is null
            ? BackendProbe.Unsupported($"Windows can't reach this {device}'s firmware.")
            : BackendProbe.Supported($"This machine is a {device}. Experimental: not tested on one yet.");
    }
}
