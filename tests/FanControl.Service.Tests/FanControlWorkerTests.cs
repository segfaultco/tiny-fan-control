using FanControl.App.Abstractions;
using FanControl.App.Hardware;
using FanControl.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FanControl.Service.Tests;

public sealed class FanControlWorkerTests
{
    [Fact]
    public async Task Worker_InitialRefreshRunsEvenWithLongInterval()
    {
        var app = new FakeFanControlApp();

        var worker = new BackgroundDeamon(
            app,
            new ClientActivity(),
            NullLogger<BackgroundDeamon>.Instance);

        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(1, app.InitCallCount);
        Assert.True(app.RefreshCallCount >= 1);
        Assert.Equal(1, app.StopCallCount);
    }

    [Fact]
    public async Task Worker_TicksApplyCurvesOnlyWhileNoClientIsWatching()
    {
        var app = new FakeFanControlApp();
        var worker = new BackgroundDeamon(app, new ClientActivity(), NullLogger<BackgroundDeamon>.Instance);

        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(2300, TestContext.Current.CancellationToken);
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(1, app.RefreshCallCount); // the full refresh right after init
        Assert.True(app.ApplyCurvesCallCount >= 1);
    }

    [Fact]
    public async Task Worker_TicksRefreshEverythingWhileAClientIsWatching()
    {
        var app = new FakeFanControlApp();
        var activity = new ClientActivity();
        activity.RecordRequest();
        var worker = new BackgroundDeamon(app, activity, NullLogger<BackgroundDeamon>.Instance);

        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(2300, TestContext.Current.CancellationToken);
        await worker.StopAsync(CancellationToken.None);

        Assert.True(app.RefreshCallCount >= 2);
        Assert.Equal(0, app.ApplyCurvesCallCount);
    }

    [Fact]
    public async Task Worker_KeepsTickingWhenACurveFails()
    {
        var app = new FakeFanControlApp { CurvesFail = true };
        var worker = new BackgroundDeamon(app, new ClientActivity(), NullLogger<BackgroundDeamon>.Instance);

        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(2300, TestContext.Current.CancellationToken);
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(1, app.RefreshCallCount);
        Assert.True(app.ApplyCurvesCallCount >= 1);
        Assert.Equal(1, app.StopCallCount);
    }
}
