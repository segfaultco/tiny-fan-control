namespace TinyFanControl.Core.Hardware;

/// <summary>
/// A source of fans and temperature sensors, such as LibreHardwareMonitor or a laptop vendor's firmware interface.
/// </summary>
/// <remarks>
/// Backends are compiled in and registered by the composition root. The service runs as LocalSystem, so loading
/// them from a plugin folder would let anyone who can write there run code as SYSTEM.
/// </remarks>
public interface IHardwareBackend
{
    /// <summary>
    /// Gets the backend's short, stable id. Every device id the backend reports starts with it and a colon,
    /// e.g. <c>lhm:/lpc/nct6798d/0/fan/0</c>.
    /// </summary>
    string Id { get; }

    /// <summary>Tells whether this machine has the backend's hardware. Cheap, and never writes to the hardware.</summary>
    BackendProbe Probe();

    /// <summary>Opens the hardware. The session owns it until it is disposed.</summary>
    Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken);
}
