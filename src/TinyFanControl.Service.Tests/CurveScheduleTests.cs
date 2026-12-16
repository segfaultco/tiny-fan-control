using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.App;
using TinyFanControl.App.Hardware;
using TinyFanControl.App.Persistence;
using TinyFanControl.Hardware.Simulation;
using Xunit;

namespace TinyFanControl.Service.Tests;

/// <summary>Runs the real daemon over the real app, with nobody watching, and looks at when each curve's sensor is read.</summary>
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

    [Fact]
    public async Task ACurveIsReadWhenItIsDueAlthoughAnotherOneProbesMoreOften()
    {
        var machine = new SimulatedBackend(
            [new SimulatedSensor("fast", 40f), new SimulatedSensor("slow", 40f)],
            [new SimulatedFan("fast-fan"), new SimulatedFan("slow-fan")]);
        using var app = new TinyFanControlApp(
            new HardwareRuntime([machine]),
            new TinyFanControlAppPersister(Path.Combine(stateDirectory, "state.json")));
        await app.InitAsync(Token);
        await app.SaveFanCurveAsync(CurveOf("fast", 2500), Token);
        await app.SaveFanCurveAsync(CurveOf("slow", 3500), Token);

        var reads = new ConcurrentQueue<long>();
        var sensor = app.TemperatureSensors.Single(item => item.Id == "sim:slow");
        var read = sensor.RefreshHandler!;
        sensor.RefreshHandler = token =>
        {
            reads.Enqueue(Stopwatch.GetTimestamp());
            return read(token);
        };

        using var daemon = new BackgroundDaemon(app, new ClientActivity(), NullLogger<BackgroundDaemon>.Instance);
        await daemon.StartAsync(Token);
        await Task.Delay(TimeSpan.FromSeconds(8.5), Token);
        await daemon.StopAsync(CancellationToken.None);

        // Sleeping for the shortest interval of any curve reads this one every 5 s. The slack is for a busy machine.
        var gaps = reads.Zip(reads.Skip(1), (from, to) => Stopwatch.GetElapsedTime(from, to).TotalSeconds).ToArray();
        Assert.NotEmpty(gaps);
        Assert.All(gaps, gap => Assert.InRange(gap, 0, 4.3));
    }

    private static FanCurveDefinition CurveOf(string name, int probeIntervalMs) =>
        new(null, name, $"sim:{name}", [$"sim:{name}-fan"], [(20f, 30), (60f, 90)], ProbeIntervalMs: probeIntervalMs);
}
