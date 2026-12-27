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
    }
}
