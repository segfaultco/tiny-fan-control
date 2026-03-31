using Xunit;

namespace FanControl.Ipc.Tests;

public sealed class ProtocolTests
{
    [Fact]
    public async Task ReadAsync_ShouldDispatch_RequestSnapshotMessage()
    {
        var protocol = new StreamProtocol();
        var message = new RequestSnapshotMessage();
        await using var stream = new MemoryStream();

        await protocol.WriteAsync(stream, message);
        stream.Position = 0;

        var result = await protocol.ReadAsync(stream);

        Assert.IsType<RequestSnapshotMessage>(result);
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_CurrentSnapshotMessage()
    {
        var protocol = new StreamProtocol();
        var message = new CurrentSnapshotMessage(
            [new CurrentSnapshotMessage.TemperatureSensorDto("sensor-1", "CPU", 42.5f, 2000)],
            [new CurrentSnapshotMessage.FanCurveDto(
                "curve-1",
                "fan-1",
                "sensor-1",
                1.5f,
                1000,
                65f,
                [new CurrentSnapshotMessage.CurvePointDto(35f, 25), new CurrentSnapshotMessage.CurvePointDto(60f, 80)])],
            [new CurrentSnapshotMessage.FanDeviceDto("fan-1", "Rear Fan", 20d, 100d, true, 1234f)]);
        await using var stream = new MemoryStream();

        await protocol.WriteAsync(stream, message);
        stream.Position = 0;

        var result = await protocol.ReadAsync(stream);

        var typed = Assert.IsType<CurrentSnapshotMessage>(result);
        Assert.Collection(
            typed.Sensors,
            sensor =>
            {
                Assert.Equal("sensor-1", sensor.Id);
                Assert.Equal("CPU", sensor.Name);
                Assert.Equal(42.5f, sensor.CurrentTemperature);
                Assert.Equal(2000, sensor.ProbeIntervalMs);
            });
        Assert.Collection(
            typed.FanCurves,
            fanCurve =>
            {
                Assert.Equal("curve-1", fanCurve.Id);
                Assert.Equal("fan-1", fanCurve.FanId);
                Assert.Equal("sensor-1", fanCurve.SensorId);
                Assert.Equal(1.5f, fanCurve.TemperatureHysteresisC);
                Assert.Equal(1000, fanCurve.ProbeIntervalMs);
                Assert.Equal(65f, fanCurve.LastAppliedPercentage);
                Assert.Collection(
                    fanCurve.Points,
                    point =>
                    {
                        Assert.Equal(35f, point.TemperatureC);
                        Assert.Equal(25, point.Percentage);
                    },
                    point =>
                    {
                        Assert.Equal(60f, point.TemperatureC);
                        Assert.Equal(80, point.Percentage);
                    });
            });
        Assert.Collection(
            typed.Fans,
            fan =>
            {
                Assert.Equal("fan-1", fan.Id);
                Assert.Equal("Rear Fan", fan.Name);
                Assert.Equal(20d, fan.MinimumSpeed);
                Assert.Equal(100d, fan.MaximumSpeed);
                Assert.True(fan.IsControllable);
                Assert.Equal(1234f, fan.CurrentSpeed);
            });
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_AttachFanCurveMessage()
    {
        var protocol = new StreamProtocol();
        var message = new AttachFanCurveMessage(
            "fan-1",
            "sensor-1",
            [new AttachFanCurveMessage.CurvePointDto(35.5f, 25), new AttachFanCurveMessage.CurvePointDto(60f, 80)],
            2.5f,
            1000);
        await using var stream = new MemoryStream();

        await protocol.WriteAsync(stream, message);
        stream.Position = 0;

        var result = await protocol.ReadAsync(stream);

        var typed = Assert.IsType<AttachFanCurveMessage>(result);
        Assert.Equal("fan-1", typed.FanId);
        Assert.Equal("sensor-1", typed.SensorId);
        Assert.Equal(2.5f, typed.TemperatureHysteresisC);
        Assert.Equal(1000, typed.ProbeIntervalMs);
        Assert.Collection(
            typed.Points,
            point =>
            {
                Assert.Equal(35.5f, point.TemperatureC);
                Assert.Equal(25, point.Percentage);
            },
            point =>
            {
                Assert.Equal(60f, point.TemperatureC);
                Assert.Equal(80, point.Percentage);
            });
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_DetachFanCurveMessage()
    {
        var protocol = new StreamProtocol();
        var message = new DetachFanCurveMessage("fan-2");
        await using var stream = new MemoryStream();

        await protocol.WriteAsync(stream, message);
        stream.Position = 0;

        var result = await protocol.ReadAsync(stream);

        var typed = Assert.IsType<DetachFanCurveMessage>(result);
        Assert.Equal("fan-2", typed.FanId);
    }

    [Fact]
    public async Task ReadAsync_ShouldThrow_WhenIdentifierIsUnknown()
    {
        var protocol = new StreamProtocol();
        await using var stream = new MemoryStream([(byte)99]);

        var action = () => protocol.ReadAsync(stream);

        await Assert.ThrowsAsync<InvalidDataException>(action);
    }

    [Fact]
    public async Task WriteAsync_ShouldWriteIdentifierBeforePayload()
    {
        var protocol = new StreamProtocol();
        var message = new DetachFanCurveMessage("fan-3");
        await using var stream = new MemoryStream();

        await protocol.WriteAsync(stream, message);
        stream.Position = 0;

        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);

        var identifier = (IMessage.IpcMessageType)reader.ReadByte();
        var fanId = reader.ReadString();

        Assert.Equal(IMessage.IpcMessageType.DetachFanCurve, identifier);
        Assert.Equal("fan-3", fanId);
    }
}
