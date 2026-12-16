using TinyFanControl.Core.Models;

namespace TinyFanControl.Core.Hardware;

/// <summary>
/// An open backend: its devices, and one hardware read per tick.
/// </summary>
/// <remarks>
/// <para>
/// Readings are cached. Only <see cref="UpdateAsync"/> reads the hardware; a device's refresh handler returns what
/// the last update read, and a reading the hardware didn't give stays <see langword="null"/>, never 0. A duty
/// controller's read-back is stricter: it gives <see langword="null"/> unless the last update read it. A controller's
/// id is a device id too, so a scope can ask for its read-back. Nothing is written to a fan before its controller is
/// acquired.
/// </para>
/// <para>
/// Releasing a controller hands its fan back even when a run that crashed drove it. The thermal profile stays as it
/// is, unless the firmware only takes a driven fan back by selecting one and can't say which is active.
/// </para>
/// <para>
/// A session may throw when its hardware fails: the runtime then goes on with the other backends, and tries again on
/// the next read.
/// </para>
/// <para>
/// A session is not thread-safe. Once it is open, its callers take turns through the app.
/// </para>
/// </remarks>
public interface IHardwareSession : IDisposable
{
    /// <summary>Gets the fans, each already paired with its controller when the backend can tell which one it is.</summary>
    IReadOnlyList<FanDevice> Fans { get; }

    /// <summary>Gets every controller, including those no fan was paired with.</summary>
    IReadOnlyList<FanController> FanControllers { get; }

    IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    /// <summary>Gets the firmware's thermal profiles, if the backend has any. Most have none.</summary>
    IReadOnlyList<ThermalProfileControl> ThermalProfiles { get; }

    /// <summary>Reads the hardware behind the devices in <paramref name="scope"/>, each device group once.</summary>
    ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken);

    /// <summary>
    /// Describes the hardware in the backend's own terms, for someone to diagnose a problem with: what chips there are,
    /// also those nothing here can use. Never writes to a fan, and leaves out serial numbers.
    /// </summary>
    /// <returns>Text for people, or empty when the devices say it all.</returns>
    string Describe() => string.Empty;
}
