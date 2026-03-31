using System.Text;

namespace FanControl.Ipc;

public sealed record AttachFanCurveMessage(
    string FanId,
    string SensorId,
    IReadOnlyList<AttachFanCurveMessage.CurvePointDto> Points,
    float TemperatureHysteresisC,
    int ProbeIntervalMs) : IMessage
{
    public sealed record CurvePointDto(float TemperatureC, int Percentage);

    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.AttachFanCurve;

    public Task<IMessage> ReadPayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var fanId = reader.ReadString();
        var sensorId = reader.ReadString();
        var temperatureHysteresisC = reader.ReadSingle();
        var probeIntervalMs = reader.ReadInt32();
        var pointCount = reader.ReadInt32();
        if (pointCount < 0)
        {
            throw new InvalidDataException("Invalid point count.");
        }

        var points = new CurvePointDto[pointCount];
        for (var i = 0; i < pointCount; i++)
        {
            var temperatureC = reader.ReadSingle();
            var percentage = reader.ReadInt32();
            points[i] = new CurvePointDto(temperatureC, percentage);
        }

        return Task.FromResult<IMessage>(new AttachFanCurveMessage(fanId, sensorId, points, temperatureHysteresisC, probeIntervalMs));
    }

    public Task WritePayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(FanId);
        writer.Write(SensorId);
        writer.Write(TemperatureHysteresisC);
        writer.Write(ProbeIntervalMs);
        writer.Write(Points.Count);

        foreach (var point in Points)
        {
            writer.Write(point.TemperatureC);
            writer.Write(point.Percentage);
        }

        writer.Flush();
        return Task.CompletedTask;
    }
}
