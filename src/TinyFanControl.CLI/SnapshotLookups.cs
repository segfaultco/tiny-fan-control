using TinyFanControl.Ipc;

namespace TinyFanControl.CLI;

/// <summary>Finds things by id, which the service compares ignoring case.</summary>
internal static class SnapshotLookups
{
    public static CurrentSnapshotMessage.FanDeviceDto? FindFan(this CurrentSnapshotMessage snapshot, string id) =>
        snapshot.Fans.FirstOrDefault(fan => string.Equals(fan.Id, id, StringComparison.OrdinalIgnoreCase));

    public static CurrentSnapshotMessage.TemperatureSensorDto? FindSensor(this CurrentSnapshotMessage snapshot, string id) =>
        snapshot.Sensors.FirstOrDefault(sensor => string.Equals(sensor.Id, id, StringComparison.OrdinalIgnoreCase));

    public static CurrentSnapshotMessage.FanCurveDto? FindCurve(this CurrentSnapshotMessage snapshot, string id) =>
        snapshot.FanCurves.FirstOrDefault(curve => string.Equals(curve.Id, id, StringComparison.OrdinalIgnoreCase));

    public static CurrentSnapshotMessage.ThermalProfileDto? FindProfile(this CurrentSnapshotMessage snapshot, string id) =>
        snapshot.Profiles.FirstOrDefault(profile => string.Equals(profile.Id, id, StringComparison.OrdinalIgnoreCase));
}
