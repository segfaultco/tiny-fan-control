using Xunit;

namespace FanControl.Ipc.Tests;

public sealed class ProtocolTests
{
    private static async Task<IMessage> RoundTripAsync(IMessage message)
    {
        var protocol = new StreamProtocol();
        await using var stream = new MemoryStream();

        await protocol.WriteAsync(stream, message);
        stream.Position = 0;

        var result = await protocol.ReadAsync(stream);
        Assert.Equal(stream.Length, stream.Position);
        return result;
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_RequestSnapshotMessage()
    {
        var result = await RoundTripAsync(new RequestSnapshotMessage());

        Assert.IsType<RequestSnapshotMessage>(result);
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_CurrentSnapshotMessage()
    {
        var message = new CurrentSnapshotMessage(
            [new CurrentSnapshotMessage.TemperatureSensorDto("sensor-1", "Ryzen 7 - Tctl", "Ryzen 7", HardwareKindDto.Cpu, 42.5f, 2000)],
            [new CurrentSnapshotMessage.FanCurveDto(
                "curve-1",
                "Case fans",
                "sensor-1",
                ["fan-1", "fan-2"],
                1.5f,
                1000,
                65f,
                [new CurvePointDto(35f, 25), new CurvePointDto(60f, 80)])],
            [
                new CurrentSnapshotMessage.FanDeviceDto("fan-1", "NCT6798D - Fan #1", "NCT6798D", HardwareKindDto.Motherboard, 20d, 100d, true, 1234f),
                new CurrentSnapshotMessage.FanDeviceDto("fan-2", "RX 9070 - Fan", "RX 9070", HardwareKindDto.Gpu, null, null, false, null),
            ]);

        var typed = Assert.IsType<CurrentSnapshotMessage>(await RoundTripAsync(message));

        var sensor = Assert.Single(typed.Sensors);
        Assert.Equal(message.Sensors[0], sensor);

        var fanCurve = Assert.Single(typed.FanCurves);
        Assert.Equal("curve-1", fanCurve.Id);
        Assert.Equal("Case fans", fanCurve.Name);
        Assert.Equal("sensor-1", fanCurve.SensorId);
        Assert.Equal(["fan-1", "fan-2"], fanCurve.FanIds);
        Assert.Equal(1.5f, fanCurve.TemperatureHysteresisC);
        Assert.Equal(1000, fanCurve.ProbeIntervalMs);
        Assert.Equal(65f, fanCurve.LastAppliedPercentage);
        Assert.Equal(message.FanCurves[0].Points, fanCurve.Points);

        Assert.Equal(message.Fans, typed.Fans);
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_SaveFanCurveMessage()
    {
        var message = new SaveFanCurveMessage(
            "3f2504e0-4f89-11d3-9a0c-0305e82c3301",
            "Case fans",
            "sensor-1",
            ["fan-1", "fan-2"],
            [new CurvePointDto(35.5f, 25), new CurvePointDto(60f, 80)],
            2.5f,
            1000);

        var typed = Assert.IsType<SaveFanCurveMessage>(await RoundTripAsync(message));

        Assert.Equal(message.CurveId, typed.CurveId);
        Assert.Equal("Case fans", typed.Name);
        Assert.Equal("sensor-1", typed.SensorId);
        Assert.Equal(["fan-1", "fan-2"], typed.FanIds);
        Assert.Equal(2.5f, typed.TemperatureHysteresisC);
        Assert.Equal(1000, typed.ProbeIntervalMs);
        Assert.Equal(message.Points, typed.Points);
    }

    [Fact]
    public async Task ReadAsync_SaveFanCurveMessageWithoutFans_RoundTrips()
    {
        var message = new SaveFanCurveMessage("curve-3", "New", "sensor-1", [], [new CurvePointDto(0, 100)], 0, 2000);

        var typed = Assert.IsType<SaveFanCurveMessage>(await RoundTripAsync(message));

        Assert.Equal("curve-3", typed.CurveId);
        Assert.Empty(typed.FanIds);
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_DeleteFanCurveMessage()
    {
        var typed = Assert.IsType<DeleteFanCurveMessage>(await RoundTripAsync(new DeleteFanCurveMessage("curve-2")));

        Assert.Equal("curve-2", typed.CurveId);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(99)]
    public async Task ReadAsync_ShouldThrow_WhenIdentifierIsUnknownOrRetired(byte identifier)
    {
        var protocol = new StreamProtocol();
        await using var stream = new MemoryStream([identifier]);

        var action = () => protocol.ReadAsync(stream);

        await Assert.ThrowsAsync<InvalidDataException>(action);
    }

    [Fact]
    public async Task WriteAsync_ShouldWriteIdentifierBeforePayload()
    {
        var protocol = new StreamProtocol();
        var message = new DeleteFanCurveMessage("curve-3");
        await using var stream = new MemoryStream();

        await protocol.WriteAsync(stream, message);
        stream.Position = 0;

        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);

        var identifier = (IMessage.IpcMessageType)reader.ReadByte();
        var curveId = reader.ReadString();

        Assert.Equal(IMessage.IpcMessageType.DeleteFanCurve, identifier);
        Assert.Equal("curve-3", curveId);
    }
}
