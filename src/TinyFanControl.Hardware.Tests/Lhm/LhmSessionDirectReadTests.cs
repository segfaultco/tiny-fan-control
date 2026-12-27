using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using TinyFanControl.App.Tests.Control;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Lhm;
using TinyFanControl.Hardware.Lhm.Direct;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lhm;

/// <summary>A CPU whose first temperature is read directly, and whose second only an update of the chip reads.</summary>
[Collection<MetricsCollection>]
public sealed class LhmSessionDirectReadTests
{
    private const string DirectId = "lhm:/cpu/0/temperature/0";
    private const string OtherId = "lhm:/cpu/0/temperature/1";
    private const string ControlId = "lhm:/cpu/0/control/0";

    private readonly FakeHardware cpu = new(HardwareType.Cpu, "CPU", "cpu", "0");
    private readonly LogRecorder log = new();
    private readonly ManualTime time = new();
    private readonly FakeSensor direct;
    private readonly FakeReader reader;

    public LhmSessionDirectReadTests()
    {
        direct = cpu.AddSensor(SensorType.Temperature, "temperature", 0, 50f);
        reader = new FakeReader(direct) { Temperature = 51f };
        cpu.AddSensor(SensorType.Temperature, "temperature", 1, 40f);
        cpu.AddSensor(SensorType.Control, "control", 0, 30f);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UpdateAsync_LeavesTheChipAloneWhenASensorReadsDirectly()
    {
        using var session = Open();
        using var listener = new HardwareUpdateListener();
        var updates = cpu.Updates;
        reader.Temperature = 63f;

        await UpdateAsync(session, DirectId);

        Assert.Equal(63f, await ReadAsync(session, DirectId));
        Assert.Equal(updates, cpu.Updates);
        Assert.Equal(new Dictionary<string, long> { ["/cpu/0"] = 1 }, listener.Updates);
    }

    [Fact]
    public async Task UpdateAsync_UpdatesTheChipForASensorThatDoesNot()
    {
        using var session = Open();
        var (updates, reads) = (cpu.Updates, reader.Reads);

        await UpdateAsync(session, DirectId, OtherId);

        Assert.Equal(updates + 1, cpu.Updates);
        Assert.Equal(reads, reader.Reads);
        Assert.Equal(50f, await ReadAsync(session, DirectId)); // the chip's value, which is as new
        Assert.Equal(40f, await ReadAsync(session, OtherId));
    }

    [Fact]
    public async Task UpdateAsync_UpdatesTheChipWhenTheDirectReadGivesNothing()
    {
        using var session = Open();
        var updates = cpu.Updates;
        reader.Temperature = null;

        await UpdateAsync(session, DirectId);

        Assert.Equal(updates + 1, cpu.Updates);
        Assert.Equal(50f, await ReadAsync(session, DirectId));
    }

    /// <summary>
    /// The chip's own value can be hours old, because direct reads leave it alone: it must stand in neither for the last
    /// direct reading nor for a new one.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_KeepsTheLastDirectReadingFor10SecondsOnceTheChipGivesNothingEither()
    {
        using var session = Open();
        reader.Temperature = 80f;
        await UpdateAsync(session, DirectId);

        (reader.Temperature, direct.GetsNothing) = (null, true);
        await UpdateAsync(session, DirectId);
        for (var seconds = 2; seconds < 10; seconds += 2)
        {
            time.Advance(TimeSpan.FromSeconds(2));
            await UpdateAsync(session, DirectId);
            Assert.Equal(80f, await ReadAsync(session, DirectId));
        }

        time.Advance(TimeSpan.FromSeconds(2));
        await UpdateAsync(session, DirectId);
        Assert.Null(await ReadAsync(session, DirectId));

        // Reading directly again also ends it, and the next reading missed is the first again.
        reader.Temperature = 52f;
        await UpdateAsync(session, DirectId);
        reader.Temperature = null;
        await UpdateAsync(session, DirectId);
        Assert.Equal(52f, await ReadAsync(session, DirectId));
    }

    /// <summary>A direct read leaves the chip's other values as they were, and an old duty must not pass for a new one.</summary>
    [Fact]
    public async Task ReadBackAsync_GivesNothingAfterADirectRead()
    {
        using var session = Open();
        var controller = Assert.IsType<DutyController>(Assert.Single(session.FanControllers));

        await UpdateAsync(session, ControlId);
        Assert.Equal(30f, await controller.ReadBackAsync(Token));

        await UpdateAsync(session, DirectId);
        Assert.Null(await controller.ReadBackAsync(Token));
    }

    [Fact]
    public async Task UpdateAsync_AllocatesNothingForADirectRead()
    {
        using var session = Open();
        var scope = ReadScope.Only(new HashSet<string> { DirectId });
        await session.UpdateAsync(scope, Token);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var update = session.UpdateAsync(scope, Token);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await update;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public async Task Open_DropsAReaderThatDisagreesWithTheChip()
    {
        reader.Temperature = 50f + DirectReaders.Tolerance + 1f;

        using var session = Open();
        await UpdateAsync(session, DirectId);

        Assert.True(reader.IsDisposed);
        Assert.Equal([LogLevel.Warning], log.Levels);
        Assert.Equal(50f, await ReadAsync(session, DirectId));
        Assert.DoesNotContain("Read directly", session.Describe());
    }

    [Fact]
    public async Task Open_DoesNotReadDirectlyWhenThereAreSeveralChipsOfAKind()
    {
        var second = new FakeHardware(HardwareType.Cpu, "CPU", "cpu", "1");
        second.AddSensor(SensorType.Temperature, "temperature", 0, 45f);

        using var session = Open(second);
        var updates = cpu.Updates;
        await UpdateAsync(session, DirectId);

        Assert.Equal(0, reader.Reads);
        Assert.Equal(updates + 1, cpu.Updates);
    }

    [Fact]
    public void Describe_NamesWhatIsReadDirectly()
    {
        using var session = Open();

        Assert.Contains("Read directly from /cpu/0: temperature #0", session.Describe());
    }

    [Fact]
    public void Dispose_ClosesTheReader()
    {
        Open().Dispose();

        Assert.True(reader.IsDisposed);
    }

    private LhmSession Open(params FakeHardware[] others) =>
        new([cpu, .. others], () => { }, _ => false, time, log, openDirectReader: hardware => hardware == cpu ? reader : null);

    private static ValueTask UpdateAsync(LhmSession session, params string[] ids) => session.UpdateAsync(ReadScope.Only(ids.ToHashSet()), Token);

    private static async Task<float?> ReadAsync(IHardwareSession session, string id)
    {
        var sensor = session.TemperatureSensors.Single(sensor => sensor.Id == id);
        await sensor.Refresh(Token);
        return sensor.CurrentTemperature;
    }

    private sealed class FakeReader(ISensor sensor) : IDirectReader
    {
        public float? Temperature { get; set; }

        public int Reads { get; private set; }

        public bool IsDisposed { get; private set; }

        public DirectReading[] Readings { get; } = [new(sensor)];

        public void Read()
        {
            Reads++;
            if (Readings[0].IsDue)
                Readings[0].Value = Temperature;
        }

        public void Dispose() => IsDisposed = true;
    }
}
