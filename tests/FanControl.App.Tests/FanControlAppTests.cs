using FanControl.App.Abstractions;
using FanControl.App.Hardware;
using FanControl.App.Persistence;
using FanControl.App.Tests.Hardware;
using FanControl.App.UseCases;
using FanControl.Core.Hardware;
using FanControl.Hardware.Simulation;
using Xunit;

namespace FanControl.App.Tests;

public sealed class FanControlAppTests : IDisposable
{
    private readonly string stateDirectory = Path.Combine(Path.GetTempPath(), "modern-fan-control-tests", Guid.NewGuid().ToString("N"));
    private readonly SimulatedSensor cpu = new("cpu", 40f);
    private readonly SimulatedSensor gpu = new("gpu", 40f);
    private readonly SimulatedFan caseFan = new("case");
    private readonly SimulatedFan gpuFan = new("gpu-fan");
    private readonly SimulatedBackend machine;

    public FanControlAppTests()
    {
        machine = new SimulatedBackend([cpu, gpu], [caseFan, gpuFan]);
    }

    private string StatePath => Path.Combine(stateDirectory, "fan-control-state.json");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(stateDirectory))
        {
            Directory.Delete(stateDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task InitAsync_ReleasesFansThatACrashedRunLeftAtAFixedSpeed()
    {
        var crashed = await StartAsync();
        await SaveCurveAsync(crashed, "sim:cpu", "sim:case");
        await crashed.ApplyCurvesAsync(Token);
        Assert.NotNull(caseFan.Percent);

        // No StopAsync: the first run crashed.
        using var restarted = await StartAsync();

        Assert.Null(caseFan.Percent);
    }

    [Fact]
    public async Task ApplyCurvesAsync_ReadsTheHardwareOnceForEveryDueCurve()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await SaveCurveAsync(app, "sim:gpu", "sim:gpu-fan");

        await app.ApplyCurvesAsync(Token);

        Assert.Equal(1, machine.Reads);
        Assert.NotNull(caseFan.Percent);
        Assert.NotNull(gpuFan.Percent);
    }

    [Fact]
    public async Task ApplyCurvesAsync_LeavesTheHardwareAloneWhileNoCurveIsDue()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case", probeIntervalMs: 60_000);
        await app.ApplyCurvesAsync(Token);

        await app.ApplyCurvesAsync(Token);

        Assert.Equal(1, machine.Reads);
    }

    [Fact]
    public async Task ApplyCurvesAsync_ReleasesTheFansOfAFailingCurveAndRunsTheOthers()
    {
        using var app = await StartAsync();
        var curve = await SaveCurveAsync(app, "sim:gpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(caseFan.Percent);

        // The curve moves to a sensor that gives no reading; another curve keeps working.
        cpu.Temperature = null;
        await SaveCurveAsync(app, "sim:cpu", "sim:case", curve.Id);
        await SaveCurveAsync(app, "sim:gpu", "sim:gpu-fan");

        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));

        Assert.Null(caseFan.Percent);
        Assert.NotNull(gpuFan.Percent);
    }

    [Fact]
    public async Task ApplyCurvesAsync_TakesTheFansBackOnceTheSensorReadsAgain()
    {
        cpu.Temperature = null;
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));

        cpu.Temperature = 40f;
        await Task.Delay(20, Token); // Past the curve's 1 ms probe interval, with room for a coarse timer.
        await app.ApplyCurvesAsync(Token);

        Assert.NotNull(caseFan.Percent);
    }

    [Fact]
    public async Task AttachFanControllerAsync_MovesTheCurveToTheNewControllerAndReleasesTheOldOne()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(caseFan.Percent);

        // The case fan turns out to be wired to the other header.
        await app.AttachFanControllerAsync("sim:case", "sim:gpu-fan", Token);
        await Task.Delay(20, Token);
        await app.ApplyCurvesAsync(Token);

        Assert.Null(caseFan.Percent);
        Assert.NotNull(gpuFan.Percent);
    }

    [Fact]
    public async Task StopAsync_ReleasesEveryFanThenSavesTheCurves()
    {
        using (var app = await StartAsync())
        {
            await SaveCurveAsync(app, "sim:cpu", "sim:case");
            await app.ApplyCurvesAsync(Token);

            await app.StopAsync(Token);
        }

        Assert.Null(caseFan.Percent);
        using var restarted = await StartAsync();
        Assert.Equal("sim:case", Assert.Single(Assert.Single(restarted.FanCurves).Fans).Id);
    }

    [Fact]
    public async Task StopAsync_KeepsTheSavedStateWhenTheHardwareNeverOpened()
    {
        Directory.CreateDirectory(stateDirectory);
        await File.WriteAllTextAsync(StatePath, "{ \"schemaVersion\": 2, \"curves\": [] }", Token);
        using var app = CreateApp(new FakeBackend("unopenable", openFailure: new IOException("The driver is gone.")));

        await Assert.ThrowsAsync<IOException>(() => app.InitAsync(Token));
        await app.StopAsync(Token);

        Assert.Equal("{ \"schemaVersion\": 2, \"curves\": [] }", await File.ReadAllTextAsync(StatePath, Token));
    }

    private FanControlApp CreateApp(IHardwareBackend backend) => new(
        new HardwareRuntime([backend]),
        new FanControlAppPersister(StatePath),
        new AttachFanControllerUseCase(),
        new SaveFanCurveUseCase());

    private async Task<FanControlApp> StartAsync()
    {
        var app = CreateApp(machine);
        await app.InitAsync(Token);
        return app;
    }

    private static Task<Core.Models.FanCurve> SaveCurveAsync(
        FanControlApp app,
        string sensorId,
        string fanId,
        Guid? id = null,
        int probeIntervalMs = 1) =>
        app.SaveFanCurveAsync(
            new FanCurveDefinition(id, "Curve", sensorId, [fanId], [(20f, 30), (60f, 90)], ProbeIntervalMs: probeIntervalMs),
            Token);
}
