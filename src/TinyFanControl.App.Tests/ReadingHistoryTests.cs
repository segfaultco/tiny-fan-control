using TinyFanControl.App.Tests.Control;
using Xunit;

namespace TinyFanControl.App.Tests;

public sealed class ReadingHistoryTests
{
    private static readonly TimeSpan Slot = TimeSpan.FromMilliseconds(ReadingHistory.SlotMs);

    private readonly ManualTime time = new();

    [Fact]
    public void Recent_IsEmpty_ForADeviceNeverRecorded()
    {
        var history = new ReadingHistory(time);
        history.Record("cpu", 50f);

        Assert.Empty(history.Recent("gpu"));
    }

    [Fact]
    public void Recent_EndsWithTheNewestReading_OneASlot_OldestFirst()
    {
        var history = new ReadingHistory(time);
        foreach (var reading in new[] { 40f, 41f, 42f })
        {
            history.Record("cpu", reading);
            time.Advance(Slot);
        }

        // Asked just after the next slot began, before its tick: the history still ends at the last reading.
        var recent = history.Recent("cpu");

        Assert.Equal(ReadingHistory.Length, recent.Length);
        Assert.Equal([40f, 41f, 42f], recent[^3..]);
        Assert.All(recent[..^3], Assert.Null);
    }

    [Fact]
    public void Record_InTheSameSlot_ReplacesTheEarlierReading()
    {
        var history = new ReadingHistory(time);
        history.Record("cpu", 40f);
        history.Record("cpu", 45f);

        Assert.Equal(45f, history.Recent("cpu")[^1]);
        Assert.Single(history.Recent("cpu"), reading => reading is not null);
    }

    [Fact]
    public void Recent_LeavesASlotNothingWasReadInEmpty()
    {
        var history = new ReadingHistory(time);
        history.Record("fan", 900f);
        time.Advance(Slot);
        history.Record("cpu", 50f); // the tick ran, but didn't read the fan
        time.Advance(Slot);
        history.Record("fan", 950f);

        Assert.Equal([900f, null, 950f], history.Recent("fan")[^3..]);
    }

    [Fact]
    public void Recent_KeepsOnly30Seconds()
    {
        var history = new ReadingHistory(time);
        for (var i = 0; i < ReadingHistory.Length + 5; i++)
        {
            history.Record("cpu", i);
            time.Advance(Slot);
        }

        var recent = history.Recent("cpu");

        Assert.Equal(ReadingHistory.Length, recent.Length);
        Assert.Equal(5f, recent[0]);
        Assert.Equal(ReadingHistory.Length + 4f, recent[^1]);
    }

    [Fact]
    public void Recent_RunsOnEmpty_OnceTheTicksStop()
    {
        var history = new ReadingHistory(time);
        history.Record("cpu", 50f);

        time.Advance(Slot * 3);
        Assert.Equal(50f, history.Recent("cpu")[^4]);

        time.Advance(Slot * ReadingHistory.Length);
        Assert.Empty(history.Recent("cpu"));
    }

    [Fact]
    public void Recent_IsEmpty_WhenEveryReadingWasMissing()
    {
        var history = new ReadingHistory(time);
        history.Record("gpu", null);

        Assert.Empty(history.Recent("gpu"));
    }
}
