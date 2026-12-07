using System.Diagnostics.Metrics;
using FanControl.App;
using FanControl.App.Hardware;
using FanControl.Core.Diagnostics;
using FanControl.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FanControl.Service.Tests;

[Collection<MetricsCollection>]
public sealed class BackgroundDaemonTests
{
    [Fact]
    public async Task Daemon_InitialRefreshRunsEvenWithLongInterval()
    {
        var app = new FakeFanControlApp();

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
        var app = new FakeFanControlApp();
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
        var app = new FakeFanControlApp();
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
    public async Task Daemon_KeepsTickingWhenACurveFails_AndWarnsOnce()
    {
        var app = new FakeFanControlApp { CurvesFail = true };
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
        listener.EnableMeasurementEvents(FanControlMetrics.TickDuration);
        var daemon = new BackgroundDaemon(
            new FakeFanControlApp { CurvesFail = curvesFail },
            new ClientActivity(),
            NullLogger<BackgroundDaemon>.Instance);

        await daemon.StartAsync(CancellationToken.None);
        var recorded = await duration.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await daemon.StopAsync(CancellationToken.None);

        Assert.True(recorded >= 0);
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
