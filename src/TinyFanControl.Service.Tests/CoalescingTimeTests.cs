using System.Diagnostics;
using Xunit;

namespace TinyFanControl.Service.Tests;

public sealed class CoalescingTimeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PeriodicTimer_FiresOnceAPeriod()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100), CoalescingTime.Instance);

        var start = Stopwatch.GetTimestamp();
        for (var tick = 0; tick < 5; tick++)
            Assert.True(await timer.WaitForNextTickAsync(Token));

        // Up to a clock tick early; how late depends on how busy the machine is.
        Assert.True(Stopwatch.GetElapsedTime(start) > TimeSpan.FromMilliseconds(480));
    }

    [Fact]
    public async Task PeriodicTimer_TakesANewPeriod()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10), CoalescingTime.Instance);

        timer.Period = TimeSpan.FromMilliseconds(50);

        Assert.True(await timer.WaitForNextTickAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Token));
    }

    /// <summary>The daemon's loop goes on inside the callback, and may end its timer there.</summary>
    [Fact]
    public async Task Dispose_WorksInsideTheCallback()
    {
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fired = 0;
        ITimer? timer = null;
        var ready = new ManualResetEventSlim();
        timer = CoalescingTime.Instance.CreateTimer(
            _ =>
            {
                ready.Wait();
                Interlocked.Increment(ref fired);
                timer!.Dispose();
                disposed.TrySetResult();
            },
            null,
            TimeSpan.FromMilliseconds(20),
            TimeSpan.FromMilliseconds(20));
        ready.Set();

        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        await Task.Delay(200, Token);

        Assert.Equal(1, fired);
        Assert.False(timer.Change(TimeSpan.Zero, TimeSpan.Zero));
    }

    [Fact]
    public async Task Change_ToInfiniteStopsTheTimer()
    {
        var fired = 0;
        using var timer = CoalescingTime.Instance.CreateTimer(_ => fired++, null, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200));

        Assert.True(timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));
        await Task.Delay(500, Token);

        Assert.Equal(0, fired);
    }
}
