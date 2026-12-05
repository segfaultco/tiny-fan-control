using System.Text;

namespace FanControl.Ipc;

public sealed record CurrentSnapshotMessage(
    IReadOnlyList<CurrentSnapshotMessage.TemperatureSensorDto> Sensors,
    IReadOnlyList<CurrentSnapshotMessage.FanCurveDto> FanCurves,
    IReadOnlyList<CurrentSnapshotMessage.FanDeviceDto> Fans) : IMessage
{
    /// <param name="Name">Full name, which usually starts with <paramref name="HardwareName"/>.</param>
    public sealed record TemperatureSensorDto(
        string Id,
        string Name,
        string HardwareName,
        HardwareKindDto HardwareKind,
        float? CurrentTemperature,
        int ProbeIntervalMs);

    /// <param name="FanIds">The fans the curve drives, in order. A fan is in at most one curve.</param>
    public sealed record FanCurveDto(
        string Id,
        string Name,
        string SensorId,
        IReadOnlyList<string> FanIds,
        float TemperatureHysteresisC,
        int ProbeIntervalMs,
        float? LastAppliedPercentage,
        IReadOnlyList<CurvePointDto> Points);

    /// <param name="Name">Full name, which usually starts with <paramref name="HardwareName"/>.</param>
    public sealed record FanDeviceDto(
        string Id,
        string Name,
        string HardwareName,
        HardwareKindDto HardwareKind,
        double? MinimumSpeed,
        double? MaximumSpeed,
        bool IsControllable,
        float? CurrentSpeed);

    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.CurrentSnapshot;

    public Task<IMessage> ReadPayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var sensors = new TemperatureSensorDto[WireFormat.ReadCount(reader, "sensor")];
        for (var i = 0; i < sensors.Length; i++)
        {
            var id = reader.ReadString();
            var name = reader.ReadString();
            var hardwareName = reader.ReadString();
            var hardwareKind = (HardwareKindDto)reader.ReadByte();
            var currentTemperature = WireFormat.ReadNullableSingle(reader);
            var probeIntervalMs = reader.ReadInt32();
            sensors[i] = new TemperatureSensorDto(id, name, hardwareName, hardwareKind, currentTemperature, probeIntervalMs);
        }

        var fanCurves = new FanCurveDto[WireFormat.ReadCount(reader, "fan curve")];
        for (var i = 0; i < fanCurves.Length; i++)
        {
            var id = reader.ReadString();
            var name = reader.ReadString();
            var sensorId = reader.ReadString();
            var fanIds = WireFormat.ReadStrings(reader);
            var temperatureHysteresisC = reader.ReadSingle();
            var probeIntervalMs = reader.ReadInt32();
            var lastAppliedPercentage = WireFormat.ReadNullableSingle(reader);
            var points = WireFormat.ReadPoints(reader);
            fanCurves[i] = new FanCurveDto(id, name, sensorId, fanIds, temperatureHysteresisC, probeIntervalMs, lastAppliedPercentage, points);
        }

        var fans = new FanDeviceDto[WireFormat.ReadCount(reader, "fan")];
        for (var i = 0; i < fans.Length; i++)
        {
            var id = reader.ReadString();
            var name = reader.ReadString();
            var hardwareName = reader.ReadString();
            var hardwareKind = (HardwareKindDto)reader.ReadByte();
            var minimumSpeed = WireFormat.ReadNullableDouble(reader);
            var maximumSpeed = WireFormat.ReadNullableDouble(reader);
            var isControllable = reader.ReadBoolean();
            var currentSpeed = WireFormat.ReadNullableSingle(reader);
            fans[i] = new FanDeviceDto(id, name, hardwareName, hardwareKind, minimumSpeed, maximumSpeed, isControllable, currentSpeed);
        }

        return Task.FromResult<IMessage>(new CurrentSnapshotMessage(sensors, fanCurves, fans));
    }

    public Task WritePayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(Sensors.Count);
        foreach (var sensor in Sensors)
        {
            writer.Write(sensor.Id);
            writer.Write(sensor.Name);
            writer.Write(sensor.HardwareName);
            writer.Write((byte)sensor.HardwareKind);
            WireFormat.WriteNullableSingle(writer, sensor.CurrentTemperature);
            writer.Write(sensor.ProbeIntervalMs);
        }

        writer.Write(FanCurves.Count);
        foreach (var fanCurve in FanCurves)
        {
            writer.Write(fanCurve.Id);
            writer.Write(fanCurve.Name);
            writer.Write(fanCurve.SensorId);
            WireFormat.WriteStrings(writer, fanCurve.FanIds);
            writer.Write(fanCurve.TemperatureHysteresisC);
            writer.Write(fanCurve.ProbeIntervalMs);
            WireFormat.WriteNullableSingle(writer, fanCurve.LastAppliedPercentage);
            WireFormat.WritePoints(writer, fanCurve.Points);
        }

        writer.Write(Fans.Count);
        foreach (var fan in Fans)
        {
            writer.Write(fan.Id);
            writer.Write(fan.Name);
            writer.Write(fan.HardwareName);
            writer.Write((byte)fan.HardwareKind);
            WireFormat.WriteNullableDouble(writer, fan.MinimumSpeed);
            WireFormat.WriteNullableDouble(writer, fan.MaximumSpeed);
            writer.Write(fan.IsControllable);
            WireFormat.WriteNullableSingle(writer, fan.CurrentSpeed);
        }

        writer.Flush();
        return Task.CompletedTask;
    }
}
