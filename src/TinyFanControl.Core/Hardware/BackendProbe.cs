namespace TinyFanControl.Core.Hardware;

/// <summary>What <see cref="IHardwareBackend.Probe"/> found, and why.</summary>
public sealed record BackendProbe(ProbeResult Result, string Reason)
{
    public static BackendProbe Supported(string reason) => new(ProbeResult.Supported, reason);

    public static BackendProbe Unsupported(string reason) => new(ProbeResult.Unsupported, reason);

    public static BackendProbe Experimental(string reason) => new(ProbeResult.Experimental, reason);

    public static BackendProbe Failed(string reason) => new(ProbeResult.Failed, reason);
}

public enum ProbeResult
{
    /// <summary>The machine has the hardware; the backend can be opened.</summary>
    Supported = 0,

    /// <summary>The machine doesn't have the hardware; the backend stays closed.</summary>
    Unsupported = 1,

    /// <summary>
    /// The machine has the hardware, but nobody has tested the backend on it; it stays closed until the configuration
    /// allows it.
    /// </summary>
    Experimental = 2,

    /// <summary>The backend threw, so nothing can be read through it for now.</summary>
    Failed = 3,
}
