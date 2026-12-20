using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.App;
using TinyFanControl.App.Hardware;
using TinyFanControl.Hardware.Simulation;
using TinyFanControl.Persistence;
using Xunit;

namespace TinyFanControl.Service.Tests;

/// <summary>Runs the real daemon over the real app and looks at when each curve's sensor is read.</summary>
[Collection<MetricsCollection>]
public sealed class CurveScheduleTests : IDisposable
{
    private readonly string stateDirectory = Path.Combine(Path.GetTempPath(), "tinyfancontrol-tests", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(stateDirectory))
            Directory.Delete(stateDirectory, recursive: true);
    }

    /// <summary>Every case at once, each on a machine of its own, because they wait on the real clock.</summary>
    [Fact]
    public Task EveryCurveIsReadWhenItIsDue() => Task.WhenAll(
        ASlowCurveIsReadWhenItIsDue(2500, 3500, 8.5, 4.3), // sleeping for the shortest interval of any curve would read it every 5 s
        ASlowCurveIsReadWhenItIsDue(1500, 2000, 5, 2.6), // and here every 3 s
        ACurveFasterThanTheDefaultSetsThePace(watched: false),
        ACurveFasterThanTheDefaultSetsThePace(watched: true));

    private async Task ASlowCurveIsReadWhenItIsDue(int fastMs, int slowMs, double seconds, double longestGap)
    {
        using var app = await StartAsync(fastMs, slowMs);

        var reads = await ReadsWhileRunningAsync(app, "slow", new ClientActivity(), TimeSpan.FromSeconds(seconds));

        // The slack is for a busy machine.
        var gaps = reads.Zip(reads.Skip(1), (from, to) => Stopwatch.GetElapsedTime(from, to).TotalSeconds).ToArray();
        Assert.NotEmpty(gaps);
        Assert.All(gaps, gap => Assert.InRange(gap, 0, longestGap));
    }

    private async Task ACurveFasterThanTheDefaultSetsThePace(bool watched)
    {
        using var app = await StartAsync(fastMs: 1500, slowMs: 60_000);
        var activity = new ClientActivity();
        if (watched)
            activity.RecordRequest();

        var reads = await ReadsWhileRunningAsync(app, "fast", activity, TimeSpan.FromSeconds(7.8));

        // 6 reads, the first at once, and 2 more in between while a client has every sensor read each 2 s. A tick every
        // 2 s would make 4 in all. The slack is for a busy machine.
        Assert.InRange(reads.Length, 5, watched ? 8 : 6);
    }

    private async Task<TinyFanControlApp> StartAsync(int fastMs, int slowMs)
    {
        var machine = new SimulatedBackend(
            [new SimulatedSensor("fast", 40f), new SimulatedSensor("slow", 40f)],
            [new SimulatedFan("fast-fan"), new SimulatedFan("slow-fan")]);
        var app = new TinyFanControlApp(
            new HardwareRuntime([machine]),
            new AppStateStore(Path.Combine(stateDirectory, Guid.NewGuid().ToString("N"), "state.json")));
        await app.InitAsync(Token);
        await app.SaveFanCurveAsync(CurveOf("fast", fastMs), Token);
        await app.SaveFanCurveAsync(CurveOf("slow", slowMs), Token);
        return app;
    }

    /// <summary>Runs the daemon for a while and returns when it read a sensor.</summary>
    private static async Task<long[]> ReadsWhileRunningAsync(TinyFanControlApp app, string sensorName, ClientActivity activity, TimeSpan duration)
    {
        var reads = new ConcurrentQueue<long>();
        var sensor = app.TemperatureSensors.Single(item => item.Id == $"sim:{sensorName}");
        var read = sensor.RefreshHandler!;
        sensor.RefreshHandler = token =>
        {
            reads.Enqueue(Stopwatch.GetTimestamp());
            return read(token);
        };

        using var daemon = new BackgroundDaemon(app, activity, NullLogger<BackgroundDaemon>.Instance);
        await daemon.StartAsync(Token);
        await Task.Delay(duration, Token);
        await daemon.StopAsync(CancellationToken.None);
        return [.. reads];
    }

    private static FanCurveDefinition CurveOf(string name, int probeIntervalMs) =>
        new(null, name, $"sim:{name}", [$"sim:{name}-fan"], [(20f, 30), (60f, 90)], ProbeIntervalMs: probeIntervalMs);
}
