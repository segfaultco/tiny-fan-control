using System.Text;

namespace FanControl.Ipc;

public sealed record CurrentSnapshotMessage(
    IReadOnlyList<CurrentSnapshotMessage.BackendDto> Backends,
    IReadOnlyList<CurrentSnapshotMessage.TemperatureSensorDto> Sensors,
    IReadOnlyList<CurrentSnapshotMessage.FanCurveDto> FanCurves,
    IReadOnlyList<CurrentSnapshotMessage.FanDeviceDto> Fans,
    IReadOnlyList<CurrentSnapshotMessage.ThermalProfileDto> Profiles) : IMessage
{
    /// <param name="Id">The backend's id, e.g. <c>lhm</c>; every device id it reports starts with it and a colon.</param>
    /// <param name="Probe">Whether this machine has the backend's hardware; a supported backend is open.</param>
    /// <param name="Reason">Why, in a sentence.</param>
    public sealed record BackendDto(string Id, ProbeResultDto Probe, string Reason);

    /// <param name="Name">Full name, which usually starts with <paramref name="HardwareName"/>.</param>
    public sealed record TemperatureSensorDto(
        string Id,
        string Name,
        string HardwareName,
        HardwareKindDto HardwareKind,
        float? CurrentTemperature,
        int ProbeIntervalMs);

    /// <param name="FanIds">The fans the curve drives, in order. A fan is in at most one curve.</param>
    /// <param name="TargetPercentage">What the curve gives at its last reading, or null while its fans are released.</param>
    public sealed record FanCurveDto(
        string Id,
        string Name,
        string SensorId,
        IReadOnlyList<string> FanIds,
        float TemperatureHysteresisC,
        int ProbeIntervalMs,
        float? TargetPercentage,
        IReadOnlyList<CurvePointDto> Points);

    /// <param name="Name">Full name, which usually starts with <paramref name="HardwareName"/>.</param>
    /// <param name="BackendId">The backend the fan comes from.</param>
    /// <param name="Control">What drives the fan, or null when it can only be monitored.</param>
    /// <param name="Mode">Whether the service drives the fan or leaves it to its firmware.</param>
    /// <param name="AppliedPercentage">
    /// What the fan was last set to, in percent: the duty, the boost, or the level's percentage. Null while its
    /// firmware runs it, and for a firmware curve (see <paramref name="UploadedTable"/>).
    /// </param>
    /// <param name="AppliedLevel">The index in <see cref="FanControlDto.Levels"/> the fan was last set to, for a level fan.</param>
    /// <param name="UploadedTable">The table the firmware runs, one output per <see cref="FanControlDto.FirmwareTemperaturesC"/> step, for a firmware curve fan.</param>
    public sealed record FanDeviceDto(
        string Id,
        string Name,
        string HardwareName,
        HardwareKindDto HardwareKind,
        string BackendId,
        FanControlDto? Control,
        FanModeDto Mode,
        float? CurrentSpeed,
        float? AppliedPercentage,
        int? AppliedLevel,
        IReadOnlyList<int>? UploadedTable);

    /// <param name="IsActive">Whether the firmware runs this profile now.</param>
    public sealed record ThermalProfileDto(string Id, string Name, bool IsActive);

    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.CurrentSnapshot;

    public Task<IMessage> ReadPayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var backends = new BackendDto[WireFormat.ReadCount(reader, "backend")];
        for (var i = 0; i < backends.Length; i++)
        {
            var id = reader.ReadString();
            var probe = (ProbeResultDto)reader.ReadByte();
            var reason = reader.ReadString();
            backends[i] = new BackendDto(id, probe, reason);
        }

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
            var targetPercentage = WireFormat.ReadNullableSingle(reader);
            var points = WireFormat.ReadPoints(reader);
            fanCurves[i] = new FanCurveDto(id, name, sensorId, fanIds, temperatureHysteresisC, probeIntervalMs, targetPercentage, points);
        }

        var fans = new FanDeviceDto[WireFormat.ReadCount(reader, "fan")];
        for (var i = 0; i < fans.Length; i++)
        {
            var id = reader.ReadString();
            var name = reader.ReadString();
            var hardwareName = reader.ReadString();
            var hardwareKind = (HardwareKindDto)reader.ReadByte();
            var backendId = reader.ReadString();
            var control = WireFormat.ReadNullableControl(reader);
            var mode = (FanModeDto)reader.ReadByte();
            var currentSpeed = WireFormat.ReadNullableSingle(reader);
            var appliedPercentage = WireFormat.ReadNullableSingle(reader);
            var appliedLevel = WireFormat.ReadNullableInt32(reader);
            var uploadedTable = WireFormat.ReadNullableInt32s(reader);
            fans[i] = new FanDeviceDto(
                id,
                name,
                hardwareName,
                hardwareKind,
                backendId,
                control,
                mode,
                currentSpeed,
                appliedPercentage,
                appliedLevel,
                uploadedTable);
        }

        var profiles = new ThermalProfileDto[WireFormat.ReadCount(reader, "thermal profile")];
        for (var i = 0; i < profiles.Length; i++)
        {
            var id = reader.ReadString();
            var name = reader.ReadString();
            var isActive = reader.ReadBoolean();
            profiles[i] = new ThermalProfileDto(id, name, isActive);
        }

        return Task.FromResult<IMessage>(new CurrentSnapshotMessage(backends, sensors, fanCurves, fans, profiles));
    }

    public Task WritePayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(Backends.Count);
        foreach (var backend in Backends)
        {
            writer.Write(backend.Id);
            writer.Write((byte)backend.Probe);
            writer.Write(backend.Reason);
        }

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
            WireFormat.WriteNullableSingle(writer, fanCurve.TargetPercentage);
            WireFormat.WritePoints(writer, fanCurve.Points);
        }

        writer.Write(Fans.Count);
        foreach (var fan in Fans)
        {
            writer.Write(fan.Id);
            writer.Write(fan.Name);
            writer.Write(fan.HardwareName);
            writer.Write((byte)fan.HardwareKind);
            writer.Write(fan.BackendId);
            WireFormat.WriteNullableControl(writer, fan.Control);
            writer.Write((byte)fan.Mode);
            WireFormat.WriteNullableSingle(writer, fan.CurrentSpeed);
            WireFormat.WriteNullableSingle(writer, fan.AppliedPercentage);
            WireFormat.WriteNullableInt32(writer, fan.AppliedLevel);
            WireFormat.WriteNullableInt32s(writer, fan.UploadedTable);
        }

        writer.Write(Profiles.Count);
        foreach (var profile in Profiles)
        {
            writer.Write(profile.Id);
            writer.Write(profile.Name);
            writer.Write(profile.IsActive);
        }

        writer.Flush();
        return Task.CompletedTask;
    }
}
