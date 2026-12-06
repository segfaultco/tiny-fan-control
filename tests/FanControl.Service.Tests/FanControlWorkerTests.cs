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

    private sealed class FakeFanControlApp : IFanControlApp
    {
        public bool CurvesFail { get; init; }

        public IReadOnlyCollection<FanDevice> Fans { get; } = Array.Empty<FanDevice>();
        public IReadOnlyCollection<FanController> FanControllers { get; } = Array.Empty<FanController>();
        public IReadOnlyCollection<FanCurve> FanCurves { get; } = Array.Empty<FanCurve>();
        public IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; } = Array.Empty<TemperatureSensor>();
        public IReadOnlyCollection<ThermalProfileControl> ThermalProfiles { get; } = Array.Empty<ThermalProfileControl>();
        public IReadOnlyCollection<BackendStatus> Backends { get; } = Array.Empty<BackendStatus>();
        public FanControlReadiness Readiness { get; private set; } = FanControlReadiness.NotInitialized;

        public int InitCallCount { get; private set; }
        public int RefreshCallCount { get; private set; }
        public int StopCallCount { get; private set; }

        public Task<FanCurve> SaveFanCurveAsync(FanCurveDefinition definition, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task AttachFanControllerAsync(string fanId, string controllerId, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public FanMode GetFanMode(string fanId)
        {
            return FanMode.Curve;
        }

        public Task DeleteFanCurveAsync(Guid curveId, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task SetFanModeAsync(string fanId, FanMode mode, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task SetThermalProfileAsync(string profileId, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task SuspendAsync(CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task ResumeAsync(CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task InitAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InitCallCount++;
            Readiness = FanControlReadiness.Ready;
            return Task.CompletedTask;
        }

        public Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RefreshCallCount++;
            return ApplyCurves();
        }

        public int ApplyCurvesCallCount { get; private set; }

        public Task ApplyCurvesAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ApplyCurvesCallCount++;
            return ApplyCurves();
        }

        private Task ApplyCurves() =>
            CurvesFail ? Task.FromException(new FanCurvesFailedException([new InvalidOperationException("No reading.")])) : Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCallCount++;
            Readiness = FanControlReadiness.Stopped;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}
