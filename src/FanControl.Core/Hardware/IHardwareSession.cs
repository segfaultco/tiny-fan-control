using FanControl.Core.Models;

namespace FanControl.Core.Hardware;

/// <summary>
/// An open backend: its devices, one hardware read per tick, and a way to hand every fan back to its firmware.
/// </summary>
/// <remarks>
/// <para>
/// Readings are cached. Only <see cref="UpdateAsync"/> reads the hardware; a device's refresh handler returns what
/// the last update read, and a reading the hardware didn't give stays <see langword="null"/>, never 0. Nothing is
/// written to a fan before its controller is acquired.
/// </para>
/// <para>
/// A session is not thread-safe. Once it is open, its callers take turns through the app.
/// </para>
/// </remarks>
public interface IHardwareSession : IDisposable
{
    /// <summary>Gets the fans, each already paired with its controller when the backend can tell which one it is.</summary>
    IReadOnlyList<FanDevice> Fans { get; }

    /// <summary>Gets every controller, including those no fan was paired with, so users can pair them by hand.</summary>
    IReadOnlyList<FanController> FanControllers { get; }

    IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    /// <summary>Gets the firmware's thermal profiles, if the backend has any. Most have none.</summary>
    IReadOnlyList<ThermalProfileControl> ThermalProfiles { get; }

    /// <summary>Reads the hardware behind the devices in <paramref name="scope"/>, each device group once.</summary>
    ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken);

    /// <summary>
    /// Hands every fan back to its firmware's automatic control, including fans a crashed run left driven. The thermal
    /// profile stays as it is, unless the firmware only takes a driven fan back by selecting one and can't say which is
    /// active.
    /// </summary>
    ValueTask ReleaseAllAsync(CancellationToken cancellationToken);
}
