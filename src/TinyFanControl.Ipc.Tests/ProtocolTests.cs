using Xunit;

namespace TinyFanControl.Ipc.Tests;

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
    public async Task ReadAsync_CurrentSnapshotMessage_MayHaveNothingOnUpdates()
    {
        var typed = Assert.IsType<CurrentSnapshotMessage>(await RoundTripAsync(new CurrentSnapshotMessage([], [], [], [], [])));
        Assert.Null(typed.Update);

        var status = new UpdateStatusDto(UpdatePhaseDto.Idle, "1.2.0", null, 0, false, null, null, null, false);
        typed = Assert.IsType<CurrentSnapshotMessage>(await RoundTripAsync(new CurrentSnapshotMessage([], [], [], [], [], Update: status)));
        Assert.Equal(status, typed.Update);
    }

    [Fact]
    public async Task ReadAsync_CurrentSnapshotMessage_GivesAFanWithoutAHistoryAnEmptyOne()
    {
        var fan = new CurrentSnapshotMessage.FanDeviceDto(
            "lhm:fan-2", "RX 9070 - Fan", "RX 9070", HardwareKindDto.Gpu, null, FanModeDto.Curve, null, null, null, null, null);

        var typed = Assert.IsType<CurrentSnapshotMessage>(await RoundTripAsync(new CurrentSnapshotMessage([], [], [], [fan], [])));

        Assert.Equal([], Assert.Single(typed.Fans).Recent);
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_UpdateMessages()
    {
        Assert.IsType<CheckForUpdatesMessage>(await RoundTripAsync(new CheckForUpdatesMessage()));
        Assert.IsType<InstallUpdateMessage>(await RoundTripAsync(new InstallUpdateMessage()));
        Assert.Equal(new SetUpdateChecksMessage(true), await RoundTripAsync(new SetUpdateChecksMessage(true)));
        Assert.Equal(new SetUpdateChecksMessage(false), await RoundTripAsync(new SetUpdateChecksMessage(false)));
    }

    [Fact]
    public async Task ReadAsync_CurrentSnapshotMessage_HasNoDiscoveryWhereTheServiceCantLook()
    {
        var typed = Assert.IsType<CurrentSnapshotMessage>(await RoundTripAsync(new CurrentSnapshotMessage([], [], [], [], [])));

        Assert.Null(typed.Discovery);
    }

    [Fact]
    public async Task ReadAsync_CurrentSnapshotMessage_CarriesAnIdleDiscovery()
    {
        var discovery = new DiscoveryDto(DiscoveryStateDto.Idle, null, [], [], null, null, null);

        var typed = Assert.IsType<CurrentSnapshotMessage>(await RoundTripAsync(new CurrentSnapshotMessage([], [], [], [], [], null, Discovery: discovery)));

        Assert.Equal((DiscoveryStateDto.Idle, (DiscoveryProgressDto?)null, (DiscoveryTestDto?)null, (int?)null, (string?)null),
            (typed.Discovery!.State, typed.Discovery.Progress, typed.Discovery.LastTest, typed.Discovery.AcceptedCandidate, typed.Discovery.Error));
        Assert.Empty(typed.Discovery.Candidates);
        Assert.Empty(typed.Discovery.Notes);
    }

    [Fact]
    public async Task ReadAsync_CurrentSnapshotMessage_HasNoHeaderCheckWhenNoneIsSent()
    {
        var typed = Assert.IsType<CurrentSnapshotMessage>(await RoundTripAsync(new CurrentSnapshotMessage([], [], [], [], [])));

        Assert.Null(typed.HeaderCheck);
    }

    [Fact]
    public void Identifiers_RunFromZeroWithoutGaps()
    {
        var identifiers = Enum.GetValues<IMessage.IpcMessageType>().Select(identifier => (int)identifier).Order();

        Assert.Equal(Enumerable.Range(0, Enum.GetValues<IMessage.IpcMessageType>().Length), identifiers);
    }

    [Theory]
    [InlineData("ec:cpu")]
    [InlineData(null)]
    public async Task ReadAsync_ShouldDispatch_IdentifyFanMessage(string? fanId)
    {
        var typed = Assert.IsType<IdentifyFanMessage>(await RoundTripAsync(new IdentifyFanMessage(fanId)));

        Assert.Equal(fanId, typed.FanId);
    }

    /// <summary>However much the hardware has to say, its message is one that can be read.</summary>
    [Fact]
    public async Task ReadAsync_TakesTheLongestDiagnosticsMessage()
    {
        var report = new string('°', DiagnosticsMessage.MaxReportLength);

        var typed = Assert.IsType<DiagnosticsMessage>(await RoundTripAsync(new DiagnosticsMessage(report + "more")));

        Assert.Equal(report, typed.Report);
    }

    [Fact]
    public async Task ReadAsync_SaveFanCurveMessageWithoutFans_RoundTrips()
    {
        var message = new SaveFanCurveMessage("curve-3", "New", "sensor-1", [], [new CurvePointDto(0, 100)], 0, 2000);

        var typed = Assert.IsType<SaveFanCurveMessage>(await RoundTripAsync(message));

        Assert.Equal("curve-3", typed.CurveId);
        Assert.Empty(typed.FanIds);
    }

    /// <summary>A hello of any version starts with the same byte, which is how each end learns the other's version.</summary>
    [Fact]
    public async Task WriteAsync_StartsAHelloWithZero()
    {
        await using var stream = new MemoryStream();

        await new StreamProtocol().WriteAsync(stream, new HelloMessage(StreamProtocol.Version), TestContext.Current.CancellationToken);

        Assert.Equal(0, stream.ToArray()[0]);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(99)]
    public async Task ReadAsync_ShouldThrow_WhenIdentifierIsUnknown(byte identifier)
    {
        var protocol = new StreamProtocol();
        await using var stream = new MemoryStream([identifier, 0, 0, 0, 0]);

        var action = () => protocol.ReadAsync(stream);

        await Assert.ThrowsAsync<InvalidDataException>(action);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public async Task ReadAsync_RefusesALengthThatNoMessageHas(int length)
    {
        await using var stream = new MemoryStream([(byte)IMessage.IpcMessageType.RequestSnapshot, .. BitConverter.GetBytes(length)]);

        await Assert.ThrowsAsync<InvalidDataException>(() => new StreamProtocol().ReadAsync(stream, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAsync_RefusesAListLongerThanItsMessage()
    {
        var protocol = new StreamProtocol();
        await using var stream = new MemoryStream();
        await protocol.WriteAsync(stream, new SaveFanCurveMessage("curve-4", "New", "sensor-1", [], [], 0, 2000), TestContext.Current.CancellationToken);
        stream.Position = stream.Length - sizeof(int); // the point count
        stream.Write(BitConverter.GetBytes(1_000_000));
        stream.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() => protocol.ReadAsync(stream, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WriteAsync_ShouldWriteIdentifierAndLengthBeforePayload()
    {
        var protocol = new StreamProtocol();
        var message = new DeleteFanCurveMessage("curve-3");
        await using var stream = new MemoryStream();

        await protocol.WriteAsync(stream, message, TestContext.Current.CancellationToken);
        stream.Position = 0;

        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);

        var identifier = (IMessage.IpcMessageType)reader.ReadByte();
        var length = reader.ReadInt32();
        var payloadStart = stream.Position;
        var curveId = reader.ReadString();

        Assert.Equal(IMessage.IpcMessageType.DeleteFanCurve, identifier);
        Assert.Equal("curve-3", curveId);
        Assert.Equal(stream.Position - payloadStart, length);
    }
}
