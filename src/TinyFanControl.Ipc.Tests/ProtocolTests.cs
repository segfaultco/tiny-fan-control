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
    public async Task ReadAsync_ShouldDispatch_RequestSnapshotMessage()
    {
        var result = await RoundTripAsync(new RequestSnapshotMessage());

        Assert.IsType<RequestSnapshotMessage>(result);
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_CurrentSnapshotMessage()
    {
        var message = new CurrentSnapshotMessage(
            [
                new CurrentSnapshotMessage.BackendDto("lhm", ProbeResultDto.Supported, "Found a Super I/O chip."),
                new CurrentSnapshotMessage.BackendDto("legion", ProbeResultDto.Unsupported, "Not a Legion."),
                new CurrentSnapshotMessage.BackendDto("ally", ProbeResultDto.Experimental, "Never tested on an Ally."),
            ],
            [new CurrentSnapshotMessage.TemperatureSensorDto("sensor-1", "Ryzen 7 - Tctl", "Ryzen 7", HardwareKindDto.Cpu, 42.5f, [null, 41f, 42.5f])],
            [new CurrentSnapshotMessage.FanCurveDto(
                "curve-1",
                "Case fans",
                "sensor-1",
                ["fan-1", "fan-2"],
                1.5f,
                1000,
                65f,
                47.5f,
                [new CurvePointDto(35f, 25), new CurvePointDto(60f, 80)])],
            [
                new CurrentSnapshotMessage.FanDeviceDto(
                    "lhm:fan-1", "NCT6798D - Fan #1", "NCT6798D", HardwareKindDto.Motherboard,
                    new FanControlDto(ControlKindDto.Duty, 100f, [], [], []),
                    FanModeDto.Curve, 1234f, 65f, null, null, 40f, [1200f, null, 1234f]),
                new CurrentSnapshotMessage.FanDeviceDto(
                    "ec:cpu", "EC - CPU fan", "EC", HardwareKindDto.Other,
                    new FanControlDto(ControlKindDto.Levels, 100f, [new FanLevelDto("Off", 0f), new FanLevelDto("Max", 100f)], [], []),
                    FanModeDto.Curve, 4000f, 100f, 1, null, null),
                new CurrentSnapshotMessage.FanDeviceDto(
                    "ec:gpu", "EC - GPU fan", "EC", HardwareKindDto.Other,
                    new FanControlDto(ControlKindDto.FirmwareCurve, 90f, [], [40f, 60f, 80f], [20, 30, 45]),
                    FanModeDto.Auto, null, null, null, [30, 55, 90], null),
                new CurrentSnapshotMessage.FanDeviceDto(
                    "lhm:fan-2", "RX 9070 - Fan", "RX 9070", HardwareKindDto.Gpu, null, FanModeDto.Curve, null, null, null, null, null),
            ],
            [
                new CurrentSnapshotMessage.ThermalProfileDto("ec:profile/quiet", "Quiet", false),
                new CurrentSnapshotMessage.ThermalProfileDto("ec:profile/performance", "Performance", true),
            ],
            "ec:cpu",
            new UpdateStatusDto(
                UpdatePhaseDto.Downloading,
                "1.2.0",
                "1.3.0",
                40,
                true,
                new DateTimeOffset(2026, 12, 11, 10, 30, 0, TimeSpan.Zero),
                "There is no network.",
                "Windows Installer couldn't install version 1.3.0 (error 1603).",
                true));

        var typed = Assert.IsType<CurrentSnapshotMessage>(await RoundTripAsync(message));

        Assert.Equal(message.Backends, typed.Backends);

        var sensor = Assert.Single(typed.Sensors);
        Assert.Equal(message.Sensors[0] with { Recent = null }, sensor with { Recent = null });
        Assert.Equal(message.Sensors[0].Recent, sensor.Recent);

        var fanCurve = Assert.Single(typed.FanCurves);
        Assert.Equal("curve-1", fanCurve.Id);
        Assert.Equal("Case fans", fanCurve.Name);
        Assert.Equal("sensor-1", fanCurve.SensorId);
        Assert.Equal(["fan-1", "fan-2"], fanCurve.FanIds);
        Assert.Equal(1.5f, fanCurve.TemperatureHysteresisC);
        Assert.Equal(1000, fanCurve.ProbeIntervalMs);
        Assert.Equal(65f, fanCurve.TargetPercentage);
        Assert.Equal(47.5f, fanCurve.TargetTemperatureC);
        Assert.Equal(message.FanCurves[0].Points, fanCurve.Points);

        // The records hold lists, which compare by reference, so the fans are compared field by field.
        Assert.Equal(message.Fans.Count, typed.Fans.Count);
        foreach (var (sent, received) in message.Fans.Zip(typed.Fans))
        {
            Assert.Equal(
                (sent.Id, sent.Name, sent.HardwareName, sent.HardwareKind, sent.Mode, sent.CurrentSpeed, sent.AppliedPercentage, sent.AppliedLevel, sent.RunningPercentage),
                (received.Id, received.Name, received.HardwareName, received.HardwareKind, received.Mode, received.CurrentSpeed, received.AppliedPercentage, received.AppliedLevel, received.RunningPercentage));
            Assert.Equal(sent.UploadedTable, received.UploadedTable);

            // A fan without a history arrives with an empty one.
            Assert.Equal(sent.Recent ?? [], received.Recent);
            Assert.Equal(sent.Control is null, received.Control is null);
            if (sent.Control is { } control)
            {
                Assert.Equal((control.Kind, control.MaxPercent), (received.Control!.Kind, received.Control.MaxPercent));
                Assert.Equal(control.Levels, received.Control.Levels);
                Assert.Equal(control.FirmwareTemperaturesC, received.Control.FirmwareTemperaturesC);
                Assert.Equal(control.FirmwareMinPercents, received.Control.FirmwareMinPercents);
            }
        }

        Assert.Equal(message.Profiles, typed.Profiles);
        Assert.Equal("ec:cpu", typed.IdentifiedFanId);
        Assert.Equal(message.Update, typed.Update);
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
    public async Task ReadAsync_ShouldDispatch_UpdateMessages()
    {
        Assert.IsType<CheckForUpdatesMessage>(await RoundTripAsync(new CheckForUpdatesMessage()));
        Assert.IsType<InstallUpdateMessage>(await RoundTripAsync(new InstallUpdateMessage()));
        Assert.Equal(new SetUpdateChecksMessage(true), await RoundTripAsync(new SetUpdateChecksMessage(true)));
        Assert.Equal(new SetUpdateChecksMessage(false), await RoundTripAsync(new SetUpdateChecksMessage(false)));
    }

    [Fact]
    public async Task ReadAsync_CurrentSnapshotMessage_CarriesTheDiscovery()
    {
        var discovery = new DiscoveryDto(
            DiscoveryStateDto.Ready,
            new DiscoveryProgressDto("Test", 0.75f, "Level 3 of 7.", true),
            [
                new DiscoveryCandidateDto(
                    0,
                    "Fan control at 0x2F.",
                    "Validated for this model",
                    "Test it.",
                    ["The firmware writes 0x80 to it.", "Its speed is at 0x84."],
                    ["Runs the fan at full speed.", "Hands it back."],
                    "Restart if it stays loud.",
                    "The fan responded.",
                    true),
                new DiscoveryCandidateDto(1, "Fan control at 0x93.", "Found in the firmware", "", [], [], "", "", false),
            ],
            ["No second fan."],
            new DiscoveryTestDto(0, true, "The fan followed.", [new DiscoveryLevelSpeedDto("full", 5200f), new DiscoveryLevelSpeedDto("1", null)], true),
            1,
            "The test was cancelled.");
        var message = new CurrentSnapshotMessage([], [], [], [], [], "ec:fan", Discovery: discovery);

        var typed = Assert.IsType<CurrentSnapshotMessage>(await RoundTripAsync(message));

        // The records hold lists, which compare by reference, so they are compared field by field.
        var received = Assert.IsType<DiscoveryDto>(typed.Discovery);
        Assert.Equal((discovery.State, discovery.Progress, discovery.AcceptedCandidate, discovery.Error), (received.State, received.Progress, received.AcceptedCandidate, received.Error));
        Assert.Equal(discovery.Notes, received.Notes);
        Assert.Equal(discovery.Candidates.Count, received.Candidates.Count);
        foreach (var (sent, got) in discovery.Candidates.Zip(received.Candidates))
        {
            Assert.Equal(sent with { Evidence = got.Evidence, TestSteps = got.TestSteps }, got);
            Assert.Equal(sent.Evidence, got.Evidence);
            Assert.Equal(sent.TestSteps, got.TestSteps);
        }

        var test = Assert.IsType<DiscoveryTestDto>(received.LastTest);
        Assert.Equal((0, true, "The fan followed.", true), (test.Candidate, test.Passed, test.Summary, test.HandedBack));
        Assert.Equal(discovery.LastTest!.Levels, test.Levels);
        Assert.Equal("ec:fan", typed.IdentifiedFanId);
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
    public async Task ReadAsync_ShouldDispatch_DiscoveryMessages()
    {
        Assert.IsType<StartDiscoveryMessage>(await RoundTripAsync(new StartDiscoveryMessage()));
        Assert.IsType<CancelDiscoveryMessage>(await RoundTripAsync(new CancelDiscoveryMessage()));
        Assert.Equal(new TestDiscoveryCandidateMessage(3), await RoundTripAsync(new TestDiscoveryCandidateMessage(3)));
        Assert.Equal(new AcceptDiscoveryCandidateMessage(2), await RoundTripAsync(new AcceptDiscoveryCandidateMessage(2)));
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_HeaderCheckMessages()
    {
        Assert.IsType<StartHeaderCheckMessage>(await RoundTripAsync(new StartHeaderCheckMessage()));
        Assert.IsType<CancelHeaderCheckMessage>(await RoundTripAsync(new CancelHeaderCheckMessage()));
    }

    [Fact]
    public async Task ReadAsync_CurrentSnapshotMessage_CarriesTheHeaderCheck()
    {
        HeaderCheckFanDto[] fans =
        [
            new("lhm:fan-1", HeaderCheckOutcomeDto.Spins),
            new("lhm:fan-4", HeaderCheckOutcomeDto.NoSpeedSignal),
            new("lhm:gpu-fan", HeaderCheckOutcomeDto.NotChecked),
        ];
        var check = new HeaderCheckDto(HeaderCheckStateDto.Done, fans);
        var discovery = new DiscoveryDto(DiscoveryStateDto.Idle, null, [], [], null, null, null);

        var typed = Assert.IsType<CurrentSnapshotMessage>(
            await RoundTripAsync(new CurrentSnapshotMessage([], [], [], [], [], Discovery: discovery, HeaderCheck: check)));

        var received = Assert.IsType<HeaderCheckDto>(typed.HeaderCheck);
        Assert.Equal(check.State, received.State);
        Assert.Equal(fans, received.Fans);
        Assert.Equal(DiscoveryStateDto.Idle, typed.Discovery!.State);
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

    [Fact]
    public async Task ReadAsync_ShouldDispatch_HelloMessage()
    {
        var typed = Assert.IsType<HelloMessage>(await RoundTripAsync(new HelloMessage(StreamProtocol.Version)));

        Assert.Equal(StreamProtocol.Version, typed.ProtocolVersion);
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_SetFanModeMessage()
    {
        var typed = Assert.IsType<SetFanModeMessage>(await RoundTripAsync(new SetFanModeMessage("ec:cpu", FanModeDto.Auto)));

        Assert.Equal(new SetFanModeMessage("ec:cpu", FanModeDto.Auto), typed);
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_SetThermalProfileMessage()
    {
        var typed = Assert.IsType<SetThermalProfileMessage>(await RoundTripAsync(new SetThermalProfileMessage("ec:profile/quiet")));

        Assert.Equal(new SetThermalProfileMessage("ec:profile/quiet"), typed);
    }

    [Theory]
    [InlineData("ec:cpu")]
    [InlineData(null)]
    public async Task ReadAsync_ShouldDispatch_IdentifyFanMessage(string? fanId)
    {
        var typed = Assert.IsType<IdentifyFanMessage>(await RoundTripAsync(new IdentifyFanMessage(fanId)));

        Assert.Equal(fanId, typed.FanId);
    }

    [Fact]
    public async Task ReadAsync_ShouldDispatch_RequestDiagnosticsMessage()
    {
        Assert.IsType<RequestDiagnosticsMessage>(await RoundTripAsync(new RequestDiagnosticsMessage()));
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
    public async Task ReadAsync_ShouldDispatch_RequestFailedMessage()
    {
        var typed = Assert.IsType<RequestFailedMessage>(await RoundTripAsync(new RequestFailedMessage("Fan 'x' was not found.")));

        Assert.Equal(new RequestFailedMessage("Fan 'x' was not found."), typed);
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
