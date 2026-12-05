using System.Text;

namespace FanControl.Ipc;

/// <summary>Creates or replaces the fan curve with <see cref="CurveId"/>. Answered with a snapshot.</summary>
/// <param name="CurveId">The curve's id (a GUID), chosen by the sender when it creates the curve.</param>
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
    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.SaveFanCurve;

    public Task<IMessage> ReadPayloadAsync(Stream stream) => ReadAsync(stream);

    public static Task<IMessage> ReadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var curveId = reader.ReadString();
        var name = reader.ReadString();
        var sensorId = reader.ReadString();
        var temperatureHysteresisC = reader.ReadSingle();
        var probeIntervalMs = reader.ReadInt32();
        var fanIds = WireFormat.ReadStrings(reader);
        var points = WireFormat.ReadPoints(reader);

        return Task.FromResult<IMessage>(new SaveFanCurveMessage(
            curveId,
            name,
            sensorId,
            fanIds,
            points,
            temperatureHysteresisC,
            probeIntervalMs));
    }

    public Task WritePayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(CurveId);
        writer.Write(Name);
        writer.Write(SensorId);
        writer.Write(TemperatureHysteresisC);
        writer.Write(ProbeIntervalMs);
        WireFormat.WriteStrings(writer, FanIds);
        WireFormat.WritePoints(writer, Points);

        writer.Flush();
        return Task.CompletedTask;
    }
}
