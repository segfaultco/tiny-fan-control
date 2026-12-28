using TinyFanControl.App;
using TinyFanControl.Core.Models;
using TinyFanControl.Ipc;
using Xunit;

namespace TinyFanControl.Service.Tests;

/// <summary>
/// "One sample a refresh, 30 s of them" is said in three places that can't reference each other: the daemon's refresh, the
/// history's slots, and the wire contract clients draw their time grid from.
/// </summary>
public sealed class ReadingHistoryContractTests
{
    [Fact]
    public void TheHistorySlot_IsOneRefresh_AsTheWireContractSays()
    {
        Assert.Equal(BackgroundDaemon.RefreshInterval, TimeSpan.FromMilliseconds(ReadingHistory.SlotMs));
        Assert.Equal(CurrentSnapshotMessage.HistoryIntervalMs, ReadingHistory.SlotMs);
        Assert.Equal(CurrentSnapshotMessage.HistoryLength, ReadingHistory.Length);
    }

    [Fact]
    public void ClientsOfferWhatACurveAccepts()
    {
        Assert.Equal(FanCurve.DefaultProbeIntervalMs, SaveFanCurveMessage.DefaultProbeIntervalMs);
        Assert.Equal(FanCurve.MinimumProbeIntervalMs, SaveFanCurveMessage.MinimumProbeIntervalMs);
        Assert.Equal(FanCurve.MaximumProbeIntervalMs, SaveFanCurveMessage.MaximumProbeIntervalMs);
        Assert.Equal(FanCurve.DefaultTemperatureHysteresisC, SaveFanCurveMessage.DefaultTemperatureHysteresisC);
        Assert.Equal(FanCurve.MaximumTemperatureHysteresisC, SaveFanCurveMessage.MaximumTemperatureHysteresisC);
        Assert.Equal(FanCurve.MaxPoints, SaveFanCurveMessage.MaxPoints);
    }

    /// <summary>The rest of a snapshot is the machine's devices, so the curves may take only a small part of a message.</summary>
    [Fact]
    public void AsManyCurvesAsThereCanBe_FitInASnapshot()
    {
        var id = new string('x', 200);
        var points = Enumerable.Repeat(new CurvePointDto(30f, 25), FanCurve.MaxPoints).ToArray();
        var curve = new CurrentSnapshotMessage.FanCurveDto(id, new string('\u6247', FanCurve.MaxNameLength), id, [id], 2f, 2000, 50f, 50f, points);
        using var payload = new MemoryStream();

        new CurrentSnapshotMessage([], [], [.. Enumerable.Repeat(curve, TinyFanControlState.MaxFanCurves)], [], []).WritePayload(new BinaryWriter(payload));

        Assert.InRange(payload.Length, 1, StreamProtocol.MaxPayloadLength / 10);
    }
}
