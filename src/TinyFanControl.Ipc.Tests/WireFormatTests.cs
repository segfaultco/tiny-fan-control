using System.Text.Json;
using Xunit;

namespace TinyFanControl.Ipc.Tests;

/// <summary>
/// What every message looks like on the pipe. The client and the service of two releases can meet, when one still runs from
/// before an update, and tell each other apart by <see cref="StreamProtocol.Version"/>. So whoever changes a row below bumps the
/// version too, which is in the first one.
/// </summary>
public sealed class WireFormatTests
{
    /// <summary>
    /// A message of each type with everything it can hold, the byte that opens it, and its fields in the order they are written.
    /// Enums have their last value somewhere: it moves when another is put before it.
    /// </summary>
    public static TheoryData<IMessage, byte, object[]> Messages => new()
    {
        { new HelloMessage(StreamProtocol.Version), 0, [1] },
        { new RequestSnapshotMessage(), 1, [] },
        {
            new CurrentSnapshotMessage(
                Backends: [new("lhm", ProbeResultDto.Failed, "No driver.")],
                Sensors: [new("lhm:cpu", "Ryzen 7 - Tctl", "Ryzen 7", HardwareKindDto.Cpu, 42.5f, [null, 41f])],
                FanCurves: [new("curve-1", "Case fans", "lhm:cpu", ["lhm:fan-1"], 2.5f, 3000, 65f, 47.5f, [new(30f, 25)])],
                Fans:
                [
                    new(
                        "lhm:fan-1", "NCT6798D - Fan #1", "NCT6798D", HardwareKindDto.Memory,
                        new(ControlKindDto.Boost, 95f, [new("Max", 90f)], [40f, 60f], [20, 30]),
                        FanModeDto.Auto, 1234f, 64f, 2, [35, 55], 43f, [1200f, null]),
                    new("lhm:fan-2", "RX 9070 - Fan", "RX 9070", HardwareKindDto.Gpu, null, FanModeDto.Curve, null, null, null, null, null, []),
                ],
                Profiles: [new("ec:profile/quiet", "Quiet", true)],
                IdentifiedFanId: "lhm:fan-1",
                Update: new(
                    UpdatePhaseDto.Finishing, "1.2.0", "1.3.0", 40, true, DateTimeOffset.FromUnixTimeMilliseconds(1_765_449_000_000),
                    "There is no network.", "Error 1603.", true),
                Discovery: new(
                    DiscoveryStateDto.Failed,
                    new("Test", 0.75f, "Level 3 of 7.", true),
                    [new(5, "Fan control at 0x2F.", "Validated", "Test it.", ["It is written."], ["Runs the fan."], "Restart.", "It responded.", true)],
                    ["No second fan."],
                    new(6, true, "The fan followed.", [new("full", 5200f), new("1", null)], true),
                    7,
                    "The test was cancelled."),
                HeaderCheck: new(HeaderCheckStateDto.Done, [new("lhm:fan-1", HeaderCheckOutcomeDto.NotChecked)])),
            2,
            [
                1, "lhm", (byte)3, "No driver.",
                1, "lhm:cpu", "Ryzen 7 - Tctl", "Ryzen 7", (byte)2, true, 42.5f, 2, false, true, 41f,
                1, "curve-1", "Case fans", "lhm:cpu", 1, "lhm:fan-1", 2.5f, 3000, true, 65f, true, 47.5f, 1, 30f, 25,
                2, "lhm:fan-1", "NCT6798D - Fan #1", "NCT6798D", (byte)6,
                true, (byte)3, 95f, 1, "Max", 90f, 2, 40f, 60f, 2, 20, 30,
                (byte)1, true, 1234f, true, 64f, true, 2, true, 2, 35, 55, true, 43f, 2, true, 1200f, false,
                "lhm:fan-2", "RX 9070 - Fan", "RX 9070", (byte)3, false, (byte)0, false, false, false, false, false, 0,
                1, "ec:profile/quiet", "Quiet", true,
                true, "lhm:fan-1",
                true, (byte)4, "1.2.0", true, "1.3.0", 40, true, true, 1_765_449_000_000, true, "There is no network.", true, "Error 1603.", true,
                true, (byte)4, true, "Test", 0.75f, "Level 3 of 7.", true,
                1, 5, "Fan control at 0x2F.", "Validated", "Test it.", 1, "It is written.", 1, "Runs the fan.", "Restart.", "It responded.", true,
                1, "No second fan.",
                true, 6, true, "The fan followed.", 2, "full", true, 5200f, "1", false, true,
                true, 7, true, "The test was cancelled.",
                true, (byte)2, 1, "lhm:fan-1", (byte)4,
            ]
        },
        { new RequestFailedMessage("Fan 'x' was not found."), 3, ["Fan 'x' was not found."] },
        {
            new SaveFanCurveMessage("curve-1", "Case fans", "lhm:cpu", ["lhm:fan-1", "lhm:fan-2"], [new(30f, 25), new(70.5f, 90)], 2.5f, 3000), 4,
            ["curve-1", "Case fans", "lhm:cpu", 2.5f, 3000, 2, "lhm:fan-1", "lhm:fan-2", 2, 30f, 25, 70.5f, 90]
        },
        { new DeleteFanCurveMessage("curve-1"), 5, ["curve-1"] },
        { new SetFanModeMessage("lhm:fan-1", FanModeDto.Auto), 6, ["lhm:fan-1", (byte)1] },
        { new SetThermalProfileMessage("ec:profile/quiet"), 7, ["ec:profile/quiet"] },
        { new IdentifyFanMessage("lhm:fan-1"), 8, [true, "lhm:fan-1"] },
        { new RequestDiagnosticsMessage(), 9, [] },
        { new DiagnosticsMessage("42 °C"), 10, ["42 °C"] },
        { new CheckForUpdatesMessage(), 11, [] },
        { new InstallUpdateMessage(), 12, [] },
        { new SetUpdateChecksMessage(true), 13, [true] },
        { new StartDiscoveryMessage(), 14, [] },
        { new TestDiscoveryCandidateMessage(3), 15, [3] },
        { new AcceptDiscoveryCandidateMessage(3), 16, [3] },
        { new CancelDiscoveryMessage(), 17, [] },
        { new StartHeaderCheckMessage(), 18, [] },
        { new CancelHeaderCheckMessage(), 19, [] },
    };

    [Theory]
    [MemberData(nameof(Messages))]
    public async Task WriteAsync_KeepsTheFormatOfItsVersion(IMessage message, byte type, object[] fields)
    {
        await using var written = new MemoryStream();
        await new StreamProtocol().WriteAsync(written, message, TestContext.Current.CancellationToken);

        Assert.Equal(BytesOf(type, fields), written.ToArray());
    }

    [Theory]
    [MemberData(nameof(Messages))]
    public async Task ReadAsync_GivesTheMessageBack(IMessage message, byte type, object[] fields)
    {
        await using var stream = new MemoryStream(BytesOf(type, fields));

        var read = await new StreamProtocol().ReadAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal(stream.Length, stream.Position);
        Assert.IsType(message.GetType(), read);
        Assert.Equal(Json(message), Json(read)); // the records hold lists, which compare by reference

        static string Json(IMessage value) => JsonSerializer.Serialize<object>(value);
    }

    [Fact]
    public void Messages_HasEveryType() =>
        Assert.Equal(Enum.GetValues<IMessage.IpcMessageType>(), Messages.Select(row => row.Data.Item1.Identifier));

    private static byte[] BytesOf(byte type, object[] fields)
    {
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        foreach (dynamic field in fields)
            writer.Write(field);

        return [type, .. BitConverter.GetBytes((int)payload.Length), .. payload.ToArray()];
    }
}
