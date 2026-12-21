namespace TinyFanControl.Ipc;

/// <summary>Creates or replaces the fan curve with <see cref="CurveId"/>. Answered with a snapshot.</summary>
/// <param name="CurveId">The curve's id (a GUID), chosen by the sender when it creates the curve.</param>
/// <param name="Name">The curve's name; blank to name it after its first fan.</param>
/// <param name="FanIds">The fans the curve drives; they leave any other curve.</param>
public sealed record SaveFanCurveMessage(
    string CurveId,
    string Name,
    string SensorId,
    IReadOnlyList<string> FanIds,
    IReadOnlyList<CurvePointDto> Points,
    float TemperatureHysteresisC,
    int ProbeIntervalMs) : IMessage
{
    // Same as TinyFanControl.Core.Models.FanCurve's.
    public const int DefaultProbeIntervalMs = 2000;
    public const int MinimumProbeIntervalMs = 1500;
    public const int MaximumProbeIntervalMs = 60_000;
    public const float MaximumTemperatureHysteresisC = 20f;
    public const int MaxNameLength = 64;

    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.SaveFanCurve;

    internal static SaveFanCurveMessage ReadPayload(BinaryReader reader)
    {
        var curveId = reader.ReadString();
        var name = reader.ReadString();
        var sensorId = reader.ReadString();
        var temperatureHysteresisC = reader.ReadSingle();
        var probeIntervalMs = reader.ReadInt32();
        var fanIds = WireFormat.ReadStrings(reader);
        var points = WireFormat.ReadPoints(reader);

        return new SaveFanCurveMessage(curveId, name, sensorId, fanIds, points, temperatureHysteresisC, probeIntervalMs);
    }

    public void WritePayload(BinaryWriter writer)
    {
        writer.Write(CurveId);
        writer.Write(Name);
        writer.Write(SensorId);
        writer.Write(TemperatureHysteresisC);
        writer.Write(ProbeIntervalMs);
        WireFormat.WriteStrings(writer, FanIds);
        WireFormat.WritePoints(writer, Points);
    }
}
