using System.Text;

namespace FanControl.Ipc;

public sealed record CurrentSnapshotMessage(
    IReadOnlyList<CurrentSnapshotMessage.TemperatureSensorDto> Sensors,
    IReadOnlyList<CurrentSnapshotMessage.FanCurveDto> FanCurves,
    IReadOnlyList<CurrentSnapshotMessage.FanDeviceDto> Fans) : IMessage
{
    public sealed record TemperatureSensorDto(string Id, string Name, float? CurrentTemperature, int ProbeIntervalMs);

    public sealed record CurvePointDto(float TemperatureC, int Percentage);

    public sealed record FanCurveDto(
        string Id,
        string FanId,
        string SensorId,
        float TemperatureHysteresisC,
        int ProbeIntervalMs,
        float? LastAppliedPercentage,
        IReadOnlyList<CurrentSnapshotMessage.CurvePointDto> Points);

    public sealed record FanDeviceDto(
        string Id,
        string Name,
        double? MinimumSpeed,
        double? MaximumSpeed,
        bool IsControllable,
        float? CurrentSpeed);

    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.CurrentSnapshot;

    public Task<IMessage> ReadPayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var sensorCount = reader.ReadInt32();
        if (sensorCount < 0)
        {
            throw new InvalidDataException("Invalid sensor count.");
        }

        var sensors = new TemperatureSensorDto[sensorCount];
        for (var i = 0; i < sensorCount; i++)
        {
            var id = reader.ReadString();
            var name = reader.ReadString();
            var hasCurrentTemperature = reader.ReadBoolean();
            float? currentTemperature = hasCurrentTemperature ? reader.ReadSingle() : null;
            var probeIntervalMs = reader.ReadInt32();
            sensors[i] = new TemperatureSensorDto(id, name, currentTemperature, probeIntervalMs);
        }

        var fanCurveCount = reader.ReadInt32();
        if (fanCurveCount < 0)
        {
            throw new InvalidDataException("Invalid fan curve count.");
        }

        var fanCurves = new FanCurveDto[fanCurveCount];
        for (var i = 0; i < fanCurveCount; i++)
        {
            var id = reader.ReadString();
            var fanId = reader.ReadString();
            var sensorId = reader.ReadString();
            var temperatureHysteresisC = reader.ReadSingle();
            var probeIntervalMs = reader.ReadInt32();
            var hasLastAppliedPercentage = reader.ReadBoolean();
            float? lastAppliedPercentage = hasLastAppliedPercentage ? reader.ReadSingle() : null;
            var pointCount = reader.ReadInt32();
            if (pointCount < 0)
            {
                throw new InvalidDataException("Invalid point count.");
            }

            var points = new CurvePointDto[pointCount];
            for (var pointIndex = 0; pointIndex < pointCount; pointIndex++)
            {
                var temperatureC = reader.ReadSingle();
                var percentage = reader.ReadInt32();
                points[pointIndex] = new CurvePointDto(temperatureC, percentage);
            }

            fanCurves[i] = new FanCurveDto(id, fanId, sensorId, temperatureHysteresisC, probeIntervalMs, lastAppliedPercentage, points);
        }

        var fanCount = reader.ReadInt32();
        if (fanCount < 0)
        {
            throw new InvalidDataException("Invalid fan count.");
        }

        var fans = new FanDeviceDto[fanCount];
        for (var i = 0; i < fanCount; i++)
        {
            var id = reader.ReadString();
            var name = reader.ReadString();
            var hasMinimumSpeed = reader.ReadBoolean();
            double? minimumSpeed = hasMinimumSpeed ? reader.ReadDouble() : null;
            var hasMaximumSpeed = reader.ReadBoolean();
            double? maximumSpeed = hasMaximumSpeed ? reader.ReadDouble() : null;
            var isControllable = reader.ReadBoolean();
            var hasCurrentSpeed = reader.ReadBoolean();
            float? currentSpeed = hasCurrentSpeed ? reader.ReadSingle() : null;
            fans[i] = new FanDeviceDto(id, name, minimumSpeed, maximumSpeed, isControllable, currentSpeed);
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
            writer.Write(sensor.CurrentTemperature is not null);
            if (sensor.CurrentTemperature is not null)
            {
                writer.Write(sensor.CurrentTemperature.Value);
            }

            writer.Write(sensor.ProbeIntervalMs);
        }

        writer.Write(FanCurves.Count);
        foreach (var fanCurve in FanCurves)
        {
            writer.Write(fanCurve.Id);
            writer.Write(fanCurve.FanId);
            writer.Write(fanCurve.SensorId);
            writer.Write(fanCurve.TemperatureHysteresisC);
            writer.Write(fanCurve.ProbeIntervalMs);
            writer.Write(fanCurve.LastAppliedPercentage is not null);
            if (fanCurve.LastAppliedPercentage is not null)
            {
                writer.Write(fanCurve.LastAppliedPercentage.Value);
            }

            writer.Write(fanCurve.Points.Count);
            foreach (var point in fanCurve.Points)
            {
                writer.Write(point.TemperatureC);
                writer.Write(point.Percentage);
            }
        }

        writer.Write(Fans.Count);
        foreach (var fan in Fans)
        {
            writer.Write(fan.Id);
            writer.Write(fan.Name);
            writer.Write(fan.MinimumSpeed is not null);
            if (fan.MinimumSpeed is not null)
            {
                writer.Write(fan.MinimumSpeed.Value);
            }

            writer.Write(fan.MaximumSpeed is not null);
            if (fan.MaximumSpeed is not null)
            {
                writer.Write(fan.MaximumSpeed.Value);
            }

            writer.Write(fan.IsControllable);
            writer.Write(fan.CurrentSpeed is not null);
            if (fan.CurrentSpeed is not null)
            {
                writer.Write(fan.CurrentSpeed.Value);
            }
        }

        writer.Flush();
        return Task.CompletedTask;
    }
}
