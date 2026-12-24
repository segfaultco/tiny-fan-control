using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.App;
using TinyFanControl.App.Hardware;
using TinyFanControl.Core.Diagnostics;
using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.Service.Tests;

[Collection<MetricsCollection>]
public sealed class BackgroundDaemonTests
{
    [Fact]
    public async Task Daemon_InitialRefreshRunsEvenWithLongInterval()
    {
        var app = new FakeTinyFanControlApp();

        var daemon = new BackgroundDaemon(
            app,
            new ClientActivity(),
            NullLogger<BackgroundDaemon>.Instance);

        await daemon.StartAsync(CancellationToken.None);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await daemon.StopAsync(CancellationToken.None);

        Assert.Equal(1, app.InitCallCount);
        Assert.True(app.RefreshCallCount >= 1);
        Assert.Equal(1, app.StopCallCount);
    }

    [Fact]
    public async Task Daemon_TicksApplyCurvesOnlyWhileNoClientIsWatching()
    {
        var app = new FakeTinyFanControlApp();
        var daemon = new BackgroundDaemon(app, new ClientActivity(), NullLogger<BackgroundDaemon>.Instance);

        await daemon.StartAsync(CancellationToken.None);
        await Task.Delay(2300, TestContext.Current.CancellationToken);
        await daemon.StopAsync(CancellationToken.None);

        Assert.Equal(1, app.RefreshCallCount); // the full refresh right after init
        Assert.True(app.ApplyCurvesCallCount >= 1);
    }

    [Fact]
    public async Task Daemon_TicksRefreshEverythingWhileAClientIsWatching()
    {
        var app = new FakeTinyFanControlApp();
        var activity = new ClientActivity();
        activity.RecordRequest();
        var daemon = new BackgroundDaemon(app, activity, NullLogger<BackgroundDaemon>.Instance);

        await daemon.StartAsync(CancellationToken.None);
        await Task.Delay(2300, TestContext.Current.CancellationToken);
        await daemon.StopAsync(CancellationToken.None);

        Assert.True(app.RefreshCallCount >= 2);
        Assert.Equal(0, app.ApplyCurvesCallCount);
    }

    [Fact]
    public async Task Daemon_SleepsWhileNothingIsDue_AndTicksOnceHoweverManyWakeIt()
    {
        using var ticks = new SemaphoreSlim(0);
        var ended = false;
        var app = new FakeTinyFanControlApp { NextTickDelay = TimeSpan.MaxValue, Ticking = () => ticks.Release() };
        using var daemon = new BackgroundDaemon(app, new ClientActivity(), NullLogger<BackgroundDaemon>.Instance)
        {
            WatchdogPeriod = TimeSpan.FromMilliseconds(500),
            FailFast = (_, _) => ended = true,
        };

        await daemon.StartAsync(CancellationToken.None);
        await Task.Delay(2500, TestContext.Current.CancellationToken); // longer than between two ticks, and than the watchdog waits
        Assert.False(ended);
        Assert.Equal(1, app.RefreshCallCount); // the full refresh right after init
        Assert.Equal(0, app.ApplyCurvesCallCount);
        Assert.True(await ticks.WaitAsync(0, TestContext.Current.CancellationToken));

        // The tick waits until all of them have called, or a late one would rightly start another.
        var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Tick = tick.Task;
        var wake = app.Wake!;
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wakers = Enumerable.Range(0, 8).Select(async _ =>
        {
            await go.Task;
            wake();
        }).ToArray();
        go.SetResult();
        await Task.WhenAll(wakers);
        Assert.True(await ticks.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        tick.SetResult();
        Assert.False(await ticks.WaitAsync(300, TestContext.Current.CancellationToken));
        await daemon.StopAsync(CancellationToken.None);

        Assert.Equal(1, app.ApplyCurvesCallCount);
        Assert.Null(app.Wake);
        wake(); // one that was on its way as the daemon stopped
    }

    [Fact]
    public async Task Daemon_WakesWhenAClientStartsToWatch()
    {
        using var ticks = new SemaphoreSlim(0);
        var app = new FakeTinyFanControlApp { NextTickDelay = TimeSpan.MaxValue, Ticking = () => ticks.Release() };
        var activity = new ClientActivity();
        using var daemon = new BackgroundDaemon(app, activity, NullLogger<BackgroundDaemon>.Instance);

        await daemon.StartAsync(CancellationToken.None);
        Assert.True(await ticks.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)); // the refresh right after init
        Assert.False(await ticks.WaitAsync(300, TestContext.Current.CancellationToken));
        activity.RecordRequest();

        Assert.True(await ticks.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await daemon.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Daemon_KeepsTickingWhenACurveFails_AndWarnsOnce()
    {
        var app = new FakeTinyFanControlApp { CurvesFail = true };
        var logger = new WarningCounter();
        var daemon = new BackgroundDaemon(app, new ClientActivity(), logger);

        await daemon.StartAsync(CancellationToken.None);
        await Task.Delay(2300, TestContext.Current.CancellationToken);
        await daemon.StopAsync(CancellationToken.None);

        Assert.Equal(1, app.RefreshCallCount);
        Assert.True(app.ApplyCurvesCallCount >= 1);
        Assert.Equal(1, logger.Warnings);
        Assert.Equal(1, app.StopCallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Daemon_RecordsHowLongATickTook(bool curvesFail)
    {
        var duration = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new MeterListener();
        listener.SetMeasurementEventCallback<double>((_, milliseconds, _, _) => duration.TrySetResult(milliseconds));
        listener.EnableMeasurementEvents(TinyFanControlMetrics.TickDuration);
        var daemon = new BackgroundDaemon(
            new FakeTinyFanControlApp { CurvesFail = curvesFail },
            new ClientActivity(),
            NullLogger<BackgroundDaemon>.Instance);

        await daemon.StartAsync(CancellationToken.None);
        var recorded = await duration.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await daemon.StopAsync(CancellationToken.None);

        Assert.True(recorded >= 0);
    }

    [Fact]
    public async Task Daemon_EndsTheProcessWhenATickHangs()
    {
        var hang = new TaskCompletionSource();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var daemon = new BackgroundDaemon(new FakeTinyFanControlApp { Tick = hang.Task }, new ClientActivity(), NullLogger<BackgroundDaemon>.Instance)
        {
            WatchdogPeriod = TimeSpan.FromMilliseconds(50),
            FailFast = (_, _) => ended.TrySetResult(),
        };

        await daemon.StartAsync(CancellationToken.None);

        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        hang.SetResult();
        await daemon.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Daemon_HandsTheFansBackThenEndsTheProcessWhenATickFails()
    {
        var app = new FakeTinyFanControlApp { Tick = Task.FromException(new IOException("Nobody expected this.")) };
        var stopsBeforeTheEnd = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var daemon = new BackgroundDaemon(app, new ClientActivity(), NullLogger<BackgroundDaemon>.Instance)
        {
            FailFast = (_, _) => stopsBeforeTheEnd.TrySetResult(app.StopCallCount),
        };

        await daemon.StartAsync(CancellationToken.None);

        Assert.Equal(1, await stopsBeforeTheEnd.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Daemon_LeavesTheProcessAloneWhileItTicksAndWhenItStops()
    {
        var ended = false;
        using var daemon = new BackgroundDaemon(new FakeTinyFanControlApp(), new ClientActivity(), NullLogger<BackgroundDaemon>.Instance)
        {
            WatchdogPeriod = TimeSpan.FromSeconds(1.3),
            FailFast = (_, _) => ended = true,
        };

        await daemon.StartAsync(CancellationToken.None);
        await Task.Delay(4500, TestContext.Current.CancellationToken); // longer than the watchdog waits
        await daemon.StopAsync(CancellationToken.None);

        Assert.False(ended);
    }

    private sealed class WarningCounter : ILogger<BackgroundDaemon>
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings++;
        }
    }
}
