using System.Globalization;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Ec.Discovery;
using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec.Transport;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Lhm;
using TinyFanControl.Hardware.Platform;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

/// <summary>
/// Firmware-assisted reads of this machine's embedded controller, live: a few minutes of reading the fields its firmware
/// declares while the CPU idles, works (up to <c>TINYFANCONTROL_EC_LOAD_MINUTES</c>, three by default) and cools down.
/// Reads only. Runs only with <c>TINYFANCONTROL_EC_READ_TESTS=1</c>, from an elevated shell with PawnIO installed,
/// and writes what it found to <c>%TEMP%\tinyfancontrol-ec-evidence.txt</c>.
/// </summary>
public sealed class RealEcReadTests
{
    public const string OptInVariable = "TINYFANCONTROL_EC_READ_TESTS";

    /// <summary>The longest the CPU works, in minutes, while the fan does not turn; three when unset.</summary>
    public const string LoadMinutesVariable = "TINYFANCONTROL_EC_LOAD_MINUTES";

    private static readonly string ReportPath = Path.Combine(Path.GetTempPath(), "tinyfancontrol-ec-evidence.txt");

    public RealEcReadTests()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable(OptInVariable) == "1",
            $"Set {OptInVariable}=1, in an elevated shell, to read this machine's embedded controller.");
    }

    [Fact]
    public async Task FirmwareAssistedReads_FindTheFanWithoutWriting()
    {
        var output = TestContext.Current.TestOutputHelper;
        var machine = MachineIdentity.Current();
        var firmware = Assert.IsType<EcFirmware>(EcFirmware.OfThisMachine());
        var plan = firmware.ReadPlan;
        Assert.SkipWhen(plan.Fields.Count == 0, "The firmware declares no field that may be read.");

        using var opened = PawnIoEmbeddedController.TryOpen(plan.Fields[0].Register);
        Assert.SkipWhen(opened is null, "The embedded controller can't be reached: run elevated, with PawnIO installed.");
        var controller = new Counting(opened!);

        // The reference the service gives discovery: the hottest CPU temperature LibreHardwareMonitor reads.
        using var sensors = await new LhmBackend().OpenAsync(TestContext.Current.CancellationToken);
        var cpus = sensors.TemperatureSensors.Where(sensor => sensor.HardwareKind == HardwareKind.Cpu).ToArray();
        output?.WriteLine($"Reference: the hottest of {cpus.Length} CPU temperatures");

        var progress = new Reporter(report => output?.WriteLine($"{DateTime.Now:HH:mm:ss} {report.Phase}: {report.Text}"));
        var recording = await EcEvidenceRecorder.RecordAsync(
            controller,
            plan,
            async cancellationToken =>
            {
                await sensors.UpdateAsync(ReadScope.All, cancellationToken);
                float? hottest = null;
                foreach (var cpu in cpus)
                {
                    await cpu.Refresh(cancellationToken);
                    if (cpu.CurrentTemperature is { } temperature && (hottest is null || temperature > hottest))
                        hottest = temperature;
                }

                return hottest;
            },
            new BusyThreadsLoad(),
            TimeProvider.System,
            Timings(),
            progress,
            TestContext.Current.CancellationToken);

        var controls = firmware.Controls;
        var findings = EcEvidenceAnalysis.Analyze(recording, machine.SystemFamily, controls);
        var report = Report(machine, recording, findings).ToArray();
        await File.WriteAllLinesAsync(ReportPath, report, TestContext.Current.CancellationToken);
        foreach (var line in report)
            output?.WriteLine(line);

        Assert.Equal(0, controller.Writes);
        Assert.NotEmpty(recording.Samples);
    }

    private static EvidenceTimings Timings()
    {
        var minutes = Environment.GetEnvironmentVariable(LoadMinutesVariable);
        return double.TryParse(minutes, NumberStyles.Float, CultureInfo.InvariantCulture, out var limit) && limit > 0
            ? EvidenceTimings.Default with { LoadLimit = TimeSpan.FromMinutes(limit) }
            : EvidenceTimings.Default;
    }

    private static IEnumerable<string> Report(MachineIdentity machine, EcRecording recording, EcEvidenceFindings findings)
    {
        yield return $"{machine.Manufacturer} {machine.SystemFamily} ({machine.Product}), firmware {machine.BiosVersion}";
        yield return $"Read {recording.Plan.Fields.Count} declared fields ({recording.Plan.Fields.Sum(field => field.Width / 8)} registers a pass) {recording.Samples.Count} times; " +
            $"left out {recording.Plan.Skipped.Count}.";
        if (recording.StoppedBecause is { } stopped)
            yield return $"Stopped early: {stopped}";

        foreach (var line in EcEvidenceAnalysis.Evidence(recording, findings))
            yield return line;

        yield return EcEvidenceAnalysis.Conclusion(recording, findings);
        yield return "";
        yield return "Left out: " + string.Join(", ", recording.Plan.Skipped.Select(field => $"{field.Name} 0x{field.Offset:X2} ({field.Reason})"));
        yield return "";
        yield return "s,loaded,reference," + string.Join(",", recording.Plan.Fields.Select(field => $"{field.Name}@{field.Register:X2}"));
        foreach (var sample in recording.Samples)
            yield return ((int)sample.Elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture) + (sample.Loaded ? ",1," : ",0,") +
                sample.Reference?.ToString("F0", CultureInfo.InvariantCulture) + "," +
                string.Join(",", sample.Values.Select(value => value.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Counts what reaches the controller; a write fails the run.</summary>
    private sealed class Counting(IEmbeddedController controller) : IEmbeddedController
    {
        public int Writes { get; private set; }

        public byte Read(byte register) => controller.Read(register);

        public int ReadBatch(ReadOnlySpan<byte> registers, Span<byte?> values) => controller.ReadBatch(registers, values);

        public byte WriteAndReadBack(byte register, byte value)
        {
            Writes++;
            throw new InvalidOperationException("A firmware-assisted read tried to write.");
        }

        public void Dispose()
        {
        }
    }

    private sealed class Reporter(Action<DiscoveryProgress> report) : IProgress<DiscoveryProgress>
    {
        public void Report(DiscoveryProgress value) => report(value);
    }
}
