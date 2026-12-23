namespace TinyFanControl.Ipc;

/// <param name="IdentifiedFanId">The fan running at full speed to be identified, or null.</param>
/// <param name="Update">How the service keeps itself up to date, or null when it doesn't.</param>
/// <param name="Discovery">What finding the machine's fan controls is doing, or null when the service can't look for them.</param>
/// <param name="HeaderCheck">What checking the fan headers is doing, or null when the service doesn't check them.</param>
public sealed record CurrentSnapshotMessage(
    IReadOnlyList<CurrentSnapshotMessage.BackendDto> Backends,
    IReadOnlyList<CurrentSnapshotMessage.TemperatureSensorDto> Sensors,
    IReadOnlyList<CurrentSnapshotMessage.FanCurveDto> FanCurves,
    IReadOnlyList<CurrentSnapshotMessage.FanDeviceDto> Fans,
    IReadOnlyList<CurrentSnapshotMessage.ThermalProfileDto> Profiles,
    string? IdentifiedFanId = null,
    UpdateStatusDto? Update = null,
    DiscoveryDto? Discovery = null,
    HeaderCheckDto? HeaderCheck = null) : IMessage
{
    /// <param name="Id">The backend's id, e.g. <c>lhm</c>; every device id it reports starts with it and a colon.</param>
    /// <param name="Probe">Whether this machine has the backend's hardware; a supported backend is open.</param>
    /// <param name="Reason">Why, in a sentence.</param>
    public sealed record BackendDto(string Id, ProbeResultDto Probe, string Reason) : IWireItem<BackendDto>
    {
        static BackendDto IWireItem<BackendDto>.Read(BinaryReader reader) => new(
            Id: reader.ReadString(),
            Probe: (ProbeResultDto)reader.ReadByte(),
            Reason: reader.ReadString());

        void IWireItem<BackendDto>.Write(BinaryWriter writer)
        {
            writer.Write(Id);
            writer.Write((byte)Probe);
            writer.Write(Reason);
        }
    }

    /// <param name="Name">Full name, which usually starts with <paramref name="HardwareName"/>.</param>
    /// <param name="Recent">
    /// The readings of the last 30 s, oldest first, one a tick (see <see cref="HistoryIntervalMs"/>); null where a tick
    /// had none. Kept only for the sensors curves read, empty for the others.
    /// </param>
    public sealed record TemperatureSensorDto(
        string Id,
        string Name,
        string HardwareName,
        HardwareKindDto HardwareKind,
        float? CurrentTemperature,
        IReadOnlyList<float?>? Recent = null) : IWireItem<TemperatureSensorDto>
    {
        static TemperatureSensorDto IWireItem<TemperatureSensorDto>.Read(BinaryReader reader) => new(
            Id: reader.ReadString(),
            Name: reader.ReadString(),
            HardwareName: reader.ReadString(),
            HardwareKind: (HardwareKindDto)reader.ReadByte(),
            CurrentTemperature: WireFormat.ReadNullableSingle(reader),
            Recent: WireFormat.ReadNullableSingles(reader));

        void IWireItem<TemperatureSensorDto>.Write(BinaryWriter writer)
        {
            writer.Write(Id);
            writer.Write(Name);
            writer.Write(HardwareName);
            writer.Write((byte)HardwareKind);
            WireFormat.WriteNullableSingle(writer, CurrentTemperature);
            WireFormat.WriteNullableSingles(writer, Recent ?? []);
        }
    }

    /// <param name="FanIds">The fans the curve drives, in order. A fan is in at most one curve.</param>
    /// <param name="TargetPercentage">What the curve gives at its last reading, or null while its fans are released.</param>
    /// <param name="TargetTemperatureC">The reading the target was set at, which the hysteresis is measured from, or null while its fans are released.</param>
    public sealed record FanCurveDto(
        string Id,
        string Name,
        string SensorId,
        IReadOnlyList<string> FanIds,
        float TemperatureHysteresisC,
        int ProbeIntervalMs,
        float? TargetPercentage,
        float? TargetTemperatureC,
        IReadOnlyList<CurvePointDto> Points) : IWireItem<FanCurveDto>
    {
        static FanCurveDto IWireItem<FanCurveDto>.Read(BinaryReader reader) => new(
            Id: reader.ReadString(),
            Name: reader.ReadString(),
            SensorId: reader.ReadString(),
            FanIds: WireFormat.ReadStrings(reader),
            TemperatureHysteresisC: reader.ReadSingle(),
            ProbeIntervalMs: reader.ReadInt32(),
            TargetPercentage: WireFormat.ReadNullableSingle(reader),
            TargetTemperatureC: WireFormat.ReadNullableSingle(reader),
            Points: WireFormat.ReadList<CurvePointDto>(reader, "point"));

        void IWireItem<FanCurveDto>.Write(BinaryWriter writer)
        {
            writer.Write(Id);
            writer.Write(Name);
            writer.Write(SensorId);
            WireFormat.WriteStrings(writer, FanIds);
            writer.Write(TemperatureHysteresisC);
            writer.Write(ProbeIntervalMs);
            WireFormat.WriteNullableSingle(writer, TargetPercentage);
            WireFormat.WriteNullableSingle(writer, TargetTemperatureC);
            WireFormat.WriteList(writer, Points);
        }
    }

    /// <param name="Name">Full name, which usually starts with <paramref name="HardwareName"/>.</param>
    /// <param name="Control">What drives the fan, or null when it can only be monitored.</param>
    /// <param name="Mode">Whether the service drives the fan or leaves it to its firmware.</param>
    /// <param name="AppliedPercentage">
    /// What the fan was last set to, in percent: the duty, the boost, or the level's percentage. Null while its
    /// firmware runs it, and for a firmware curve (see <paramref name="UploadedTable"/>).
    /// </param>
    /// <param name="AppliedLevel">The index in <see cref="FanControlDto.Levels"/> the fan was last set to, for a level fan.</param>
    /// <param name="UploadedTable">The table the firmware runs, one output per <see cref="FanControlDto.FirmwareTemperaturesC"/> step, for a firmware curve fan.</param>
    /// <param name="RunningPercentage">
    /// What a degraded duty fan runs instead of <paramref name="AppliedPercentage"/>, as its hardware reports it: it
    /// didn't take its duty even when written again. Null while the fan runs what it was set to, or nobody can tell.
    /// </param>
    /// <param name="Recent">
    /// The speeds of the last 30 s in RPM, oldest first, one a tick; null where a tick had none, as most do while no
    /// client watches. Kept only for the fans curves drive, empty for the others.
    /// </param>
    public sealed record FanDeviceDto(
        string Id,
        string Name,
        string HardwareName,
        HardwareKindDto HardwareKind,
        FanControlDto? Control,
        FanModeDto Mode,
        float? CurrentSpeed,
        float? AppliedPercentage,
        int? AppliedLevel,
        IReadOnlyList<int>? UploadedTable,
        float? RunningPercentage,
        IReadOnlyList<float?>? Recent = null) : IWireItem<FanDeviceDto>
    {
        static FanDeviceDto IWireItem<FanDeviceDto>.Read(BinaryReader reader) => new(
            Id: reader.ReadString(),
            Name: reader.ReadString(),
            HardwareName: reader.ReadString(),
            HardwareKind: (HardwareKindDto)reader.ReadByte(),
            Control: WireFormat.ReadNullable<FanControlDto>(reader),
            Mode: (FanModeDto)reader.ReadByte(),
            CurrentSpeed: WireFormat.ReadNullableSingle(reader),
            AppliedPercentage: WireFormat.ReadNullableSingle(reader),
            AppliedLevel: WireFormat.ReadNullableInt32(reader),
            UploadedTable: WireFormat.ReadNullableInt32s(reader),
            RunningPercentage: WireFormat.ReadNullableSingle(reader),
            Recent: WireFormat.ReadNullableSingles(reader));

        void IWireItem<FanDeviceDto>.Write(BinaryWriter writer)
        {
            writer.Write(Id);
            writer.Write(Name);
            writer.Write(HardwareName);
            writer.Write((byte)HardwareKind);
            WireFormat.WriteNullable(writer, Control);
            writer.Write((byte)Mode);
            WireFormat.WriteNullableSingle(writer, CurrentSpeed);
            WireFormat.WriteNullableSingle(writer, AppliedPercentage);
            WireFormat.WriteNullableInt32(writer, AppliedLevel);
            WireFormat.WriteNullableInt32s(writer, UploadedTable);
            WireFormat.WriteNullableSingle(writer, RunningPercentage);
            WireFormat.WriteNullableSingles(writer, Recent ?? []);
        }
    }

    /// <param name="IsActive">Whether the firmware runs this profile now.</param>
    public sealed record ThermalProfileDto(string Id, string Name, bool IsActive) : IWireItem<ThermalProfileDto>
    {
        static ThermalProfileDto IWireItem<ThermalProfileDto>.Read(BinaryReader reader) => new(
            Id: reader.ReadString(),
            Name: reader.ReadString(),
            IsActive: reader.ReadBoolean());

        void IWireItem<ThermalProfileDto>.Write(BinaryWriter writer)
        {
            writer.Write(Id);
            writer.Write(Name);
            writer.Write(IsActive);
        }
    }

    /// <summary>How far apart the samples of a <c>Recent</c> list are: one tick of the service.</summary>
    public const int HistoryIntervalMs = 2000;

    /// <summary>How many samples a <c>Recent</c> list holds at most: 30 s of ticks.</summary>
    public const int HistoryLength = 15;

    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.CurrentSnapshot;

    internal static CurrentSnapshotMessage ReadPayload(BinaryReader reader) => new(
        Backends: WireFormat.ReadList<BackendDto>(reader, "backend"),
        Sensors: WireFormat.ReadList<TemperatureSensorDto>(reader, "sensor"),
        FanCurves: WireFormat.ReadList<FanCurveDto>(reader, "fan curve"),
        Fans: WireFormat.ReadList<FanDeviceDto>(reader, "fan"),
        Profiles: WireFormat.ReadList<ThermalProfileDto>(reader, "thermal profile"),
        IdentifiedFanId: WireFormat.ReadNullableString(reader),
        Update: WireFormat.ReadNullable<UpdateStatusDto>(reader),
        Discovery: WireFormat.ReadNullable<DiscoveryDto>(reader),
        HeaderCheck: WireFormat.ReadNullable<HeaderCheckDto>(reader));

    public void WritePayload(BinaryWriter writer)
    {
        WireFormat.WriteList(writer, Backends);
        WireFormat.WriteList(writer, Sensors);
        WireFormat.WriteList(writer, FanCurves);
        WireFormat.WriteList(writer, Fans);
        WireFormat.WriteList(writer, Profiles);
        WireFormat.WriteNullableString(writer, IdentifiedFanId);
        WireFormat.WriteNullable(writer, Update);
        WireFormat.WriteNullable(writer, Discovery);
        WireFormat.WriteNullable(writer, HeaderCheck);
    }
}
