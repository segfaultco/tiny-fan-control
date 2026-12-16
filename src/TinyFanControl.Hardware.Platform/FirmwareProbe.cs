using TinyFanControl.Core.Hardware;

namespace TinyFanControl.Hardware.Platform;

public static class FirmwareProbe
{
    /// <summary>Probes a machine the backend knows: its firmware must answer, and the user must accept an untested one.</summary>
    /// <param name="backendId">The backend's id, which its options are configured under.</param>
    /// <param name="device">What the machine is called.</param>
    /// <param name="isTested">Whether the backend was tested on such a machine.</param>
    /// <param name="options">Whether the user accepted an untested backend.</param>
    /// <param name="open">Opens the machine's firmware interface, or returns <see langword="null"/> when there is none.</param>
    public static BackendProbe Run(string backendId, string device, bool isTested, ExperimentalOptions options, Func<IDisposable?> open)
    {
        if (!isTested && !options.Experimental)
        {
            return BackendProbe.Experimental(
                $"Not tested on a {device} yet. To try it, set TinyFanControl:Backends:{backendId}:{nameof(ExperimentalOptions.Experimental)} to true in the service's configuration.");
        }

        using var firmware = open();
        if (firmware is null)
            return BackendProbe.Unsupported($"Windows can't reach this {device}'s firmware.");

        return BackendProbe.Supported(isTested ? $"This machine is a {device}." : $"This machine is a {device}. Experimental: not tested on one yet.");
    }
}
