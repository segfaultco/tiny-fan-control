namespace FanControl.Core.Hardware;

/// <summary>What <see cref="IHardwareBackend.Probe"/> found, and why.</summary>
public sealed record BackendProbe(ProbeResult Result, string Reason)
{
    public static BackendProbe Supported(string reason) => new(ProbeResult.Supported, reason);

    public static BackendProbe Unsupported(string reason) => new(ProbeResult.Unsupported, reason);
}

public enum ProbeResult
{
    /// <summary>The machine has the hardware; the backend can be opened.</summary>
    Supported = 0,

    /// <summary>The machine doesn't have the hardware; the backend stays closed.</summary>
    Unsupported = 1,
}
