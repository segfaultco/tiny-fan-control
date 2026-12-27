using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Ec.Discovery;
using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec.Transport;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

public sealed class EcEvidenceTests
{
    private readonly AutoTime time = new();
    private readonly FakeCpuLoad load = new();
    private readonly LoadedLaptop laptop;

    public EcEvidenceTests()
    {
        laptop = new LoadedLaptop(time, load);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// A ThinkPad-like table: bit flags at 0x00, the fan mode at 0x2F, which its code writes 0x80, 0 and 7 to and tests
    /// for 0x40, temperatures from 0x78, a page selector at 0x81 that its code stores a local into, the speed at 0x84, a
    /// battery window at 0xA0 declared twice, and a 16-byte serial number at 0xB0.
    /// </summary>
    internal static byte[] Dsdt() => new SyntheticAml()
        .Region("ECOR", space: 0x03, offset: 0)
        .Field(
            "ECOR",
            ("FLG0", 1),
            ("FLG1", 1),
            (null, 6),
            (null, (0x2F - 0x01) * 8),
            ("HFSP", 8),
            (null, (0x78 - 0x30) * 8),
            ("TMP0", 8),
            ("TMP1", 8),
            ("TMP2", 8),
            ("TMP3", 8),
            (null, (0x81 - 0x7C) * 8),
            ("HIID", 8),
            (null, 16),
            ("HSPD", 16),
            (null, (0xA0 - 0x86) * 8),
            ("SBRC", 16),
            (null, (0xB0 - 0xA2) * 8),
            ("SBDN", 128))
        .Field("ECOR", (null, 0xA0 * 8), ("SBFC", 16))
        .Store(0x80, "HFSP")
        .Store(0, "HFSP")
        .Store(7, "HFSP")
        .Compare("HFSP", 0x40)
        .Raw([0x70, 0x60, .. SyntheticAml.NameString("HIID")])
        .Build();

    [Fact]
    public void Plan_ReadsOnlyPlainValuesTheFirmwareDeclares()
    {
        var plan = EcFirmware.Of(Dsdt()).ReadPlan;

        Assert.Equal(["HFSP", "TMP0", "TMP1", "TMP2", "TMP3", "HSPD"], plan.Fields.Select(field => field.Name));
        Assert.Equal(7, plan.ReadsPerPass);
        Assert.Equal(
            [("FLG0", "bit flags"), ("FLG1", "bit flags"), ("HIID", "the firmware's code writes it"), ("SBRC", "a paged window, declared more than once"),
             ("SBFC", "a paged window, declared more than once"), ("SBDN", "wider than 16 bits")],
            plan.Skipped.Select(field => (field.Name, field.Reason)));
    }

    [Fact]
    public void Plan_OfAControlDeclaredTwice_ReadsTheRegisterThatATestWrites()
    {
        var firmware = EcFirmware.Of(new SyntheticAml()
            .Region("ECOR", space: 0x03, offset: 0)
            .Field("ECOR", (null, 0x2F * 8), ("HFSP", 8))
            .Field("ECOR", (null, 0x10 * 8), ("HFSP", 8))
            .Store(0x80, "HFSP")
            .Store(0, "HFSP")
            .Store(7, "HFSP")
            .Build());

        Assert.Equal(0x2F, Assert.Single(firmware.Controls).Field.Offset);
        Assert.Equal(0x2F, Assert.Single(firmware.ReadPlan.Fields).Register);
    }

    [Fact]
    public void FindUses_FindsEveryFieldTheCodeStoresInto()
    {
        var table = new SyntheticAml()
            .Region("ECOR", space: 0x03, offset: 0)
            .Field("ECOR", ("CNST", 8), ("LOCL", 8), ("ARGS", 8), ("NAME", 8), ("READ", 8))
            .Store(5, "CNST")
            .Raw([0x70, 0x60, .. SyntheticAml.NameString("LOCL")])
            .Raw([0x70, 0x69, .. SyntheticAml.NameString("ARGS")])
            .Raw([0x70, .. SyntheticAml.NameString("READ"), .. SyntheticAml.NameString("NAME")])
            .Compare("READ", 1)
            .Build();

        var uses = Aml.FindUses(table, Aml.MapEmbeddedControllerFields(table));

        Assert.Equal(["ARGS", "CNST", "LOCL", "NAME"], uses.Stored.Order());
        Assert.Equal(["CNST", "READ"], uses.Constants.Keys.Order());
        Assert.Equal([5L], uses.Constants["CNST"].Written);
        Assert.Empty(uses.Constants["READ"].Written);
    }

    [Fact]
    public async Task Record_ReadsOnlyThePlannedRegistersAndStopsTheLoad()
    {
        var recording = await RecordAsync();

        Assert.Null(recording.StoppedBecause);
        Assert.InRange(recording.Samples.Count, 55, 75);
        Assert.Equal(new byte[] { 0x2F, 0x78, 0x79, 0x7A, 0x7B, 0x84, 0x85 }, laptop.ReadRegisters.Order());
        Assert.Contains(recording.Samples, sample => sample.Loaded);
        Assert.False(load.IsRunning);
        Assert.Equal(1, load.Starts);
    }

    [Fact]
    public async Task Record_EndsTheLoadAtItsMinimumOnceTheFanTurned()
    {
        var recording = await RecordAsync();

        var loaded = recording.Samples.Where(sample => sample.Loaded).ToArray();
        Assert.InRange((loaded[^1].Elapsed - loaded[0].Elapsed).TotalSeconds, 38, 41);
    }

    [Fact]
    public async Task Record_IdlesUntilTheLaptopStopsCoolingFromEarlierWork()
    {
        // As a ThinkPad X1 Carbon Gen 8 was after a build: 94 °C with its fan turning before the work began.
        laptop.Temperature = 94;

        var recording = await RecordAsync();

        var lastIdle = recording.Samples.TakeWhile(sample => !sample.Loaded).Last();
        Assert.InRange(lastIdle.Elapsed.TotalSeconds, 20, 180);
        Assert.Equal(0, lastIdle.Values[^1]);
        Assert.Equal("HSPD", Assert.Single(Analyze(recording).Speeds).Field.Name);
    }

    [Fact]
    public async Task Record_TakesPassesEnoughToTellWhetherTheLaptopStillCools()
    {
        // A ThinkPad X1 Carbon Gen 8 takes about 1.3 s a pass: 8 passes in the first 10 s.
        laptop.Temperature = 94;

        var recording = await RecordAsync(EvidenceTimings.Default with { SampleEvery = TimeSpan.FromSeconds(1.3) });

        var lastIdle = recording.Samples.TakeWhile(sample => !sample.Loaded).Last();
        Assert.InRange(lastIdle.Values[1], 45, 47);
    }

    [Fact]
    public async Task Record_StartsTheWorkAtItsLimitWhileTheLaptopStillCools()
    {
        laptop.Temperature = 94;

        var recording = await RecordAsync(EvidenceTimings.Default with { IdleLimit = TimeSpan.FromSeconds(20) });

        var lastIdle = recording.Samples.TakeWhile(sample => !sample.Loaded).Last();
        Assert.InRange(lastIdle.Elapsed.TotalSeconds, 18, 20);
        Assert.InRange(lastIdle.Values[1], 47, 94);
    }

    [Fact]
    public async Task Record_KeepsTheCpuWorkingUntilItsLimitWhileTheFanDoesNotTurn()
    {
        laptop.FanIsBroken = true;

        var recording = await RecordAsync();

        var loaded = recording.Samples.Where(sample => sample.Loaded).ToArray();
        Assert.InRange((loaded[^1].Elapsed - loaded[0].Elapsed).TotalSeconds, 175, 180);
        Assert.False(load.IsRunning);
    }

    [Fact]
    public async Task Record_KeepsTheCpuWorkingThroughAByteMeantForAnotherReader()
    {
        laptop.FanIsBroken = true;

        // Both high bytes of the same sample must agree for a stray 0x2A00 to reach the analysis.
        laptop.StrayBytes.Add((0x85, 61, 0x2A));
        laptop.StrayBytes.Add((0x85, 62, 0x2A));

        var recording = await RecordAsync();

        var loaded = recording.Samples.Where(sample => sample.Loaded).ToArray();
        Assert.Contains(recording.Samples, sample => sample.Values.Contains(0x2A00));
        Assert.InRange((loaded[^1].Elapsed - loaded[0].Elapsed).TotalSeconds, 175, 180);
    }

    [Fact]
    public async Task Analyze_IgnoresBytesMeantForAnotherReader()
    {
        laptop.StrayBytes.Add((0x78, 30, 0x90));
        laptop.StrayBytes.Add((0x2F, 40, 0x90));

        var findings = await AnalyzeAsync();

        Assert.Contains(findings.Temperatures, finding => finding.Field.Name == "TMP0" && finding.High < 0x90);
        Assert.True(Assert.Single(findings.Controls, control => control.Candidate.Field.Name == "HFSP").HeldItsAutomaticValue);
        Assert.NotNull(findings.Proposal);
    }

    [Fact]
    public async Task Analyze_FindsTemperaturesThatLagBehindTheLoad()
    {
        laptop.WarmUpSeconds = 40;
        laptop.FanIsBroken = true;

        var findings = await AnalyzeAsync();

        Assert.Contains(findings.Temperatures, finding => finding.Field.Name == "TMP0");
        Assert.Null(findings.Proposal);
    }

    [Fact]
    public async Task Analyze_FindsAFanThatTurnedOnlyOnceTheFirmwareLetTheCpuRun()
    {
        // As a ThinkPad X1 Carbon Gen 8 did: held near 62 °C with the fan off until its power mode changed mid-run.
        laptop.WarmUpSeconds = 60;
        laptop.LimitedTo = 62;
        laptop.LimitLiftsAfter = TimeSpan.FromSeconds(120);
        laptop.FanStartsAt = 65;

        var findings = await AnalyzeAsync();

        Assert.Equal("HSPD", Assert.Single(findings.Speeds).Field.Name);
        Assert.Contains(findings.Temperatures, finding => finding.Field.Name == "TMP0");
        Assert.NotNull(findings.Proposal);
    }

    [Fact]
    public async Task Record_StopsAtTheFirstFieldThatDoesNotAnswer()
    {
        laptop.AnswersFor = 20;

        var recording = await RecordAsync();

        Assert.Contains("didn't answer, so reading stopped", recording.StoppedBecause);
        Assert.Equal(2, recording.Samples.Count);
        Assert.Equal(21, laptop.Reads);
        Assert.False(load.IsRunning);
    }

    [Fact]
    public async Task Record_NeverWrites()
    {
        var recording = await RecordAsync();

        Assert.NotEmpty(recording.Samples);
        Assert.Equal(0, laptop.Writes);
    }

    [Fact]
    public async Task Analyze_FindsTheSpeedTheTemperaturesAndTheControl()
    {
        var findings = await AnalyzeAsync();

        var speed = Assert.Single(findings.Speeds);
        Assert.Equal("HSPD", speed.Field.Name);
        Assert.True(speed.LoadRpm - speed.IdleRpm > 1000, $"{speed.IdleRpm} → {speed.LoadRpm}");
        Assert.Equal(["TMP0", "TMP1"], findings.Temperatures.Select(finding => finding.Field.Name).Order());
        Assert.True(Assert.Single(findings.Controls).HeldItsAutomaticValue);

        var proposal = Assert.IsType<TinyFanControl.Hardware.Ec.Profiles.EcProfile>(findings.Proposal);
        Assert.Null(proposal.Problem());
        Assert.Equal((0x84, 16, false), (proposal.Fan.RpmRegister, proposal.Fan.RpmWidth, proposal.Fan.RpmBigEndian));
        Assert.Equal((0x2F, 0x80), (proposal.Fan.Control!.Register, proposal.Fan.Control.AutoValue));
        Assert.Equal(["TMP0", "TMP1"], proposal.Temperatures.Select(temperature => temperature.Name).Order());
    }

    [Fact]
    public async Task Analyze_LeavesOutAControlThatDidNotHoldItsAutomaticValue()
    {
        laptop.Mode = 0x03;

        var findings = await AnalyzeAsync();

        Assert.False(Assert.Single(findings.Controls).HeldItsAutomaticValue);
        Assert.Null(Assert.IsType<TinyFanControl.Hardware.Ec.Profiles.EcProfile>(findings.Proposal).Fan.Control);
    }

    [Fact]
    public async Task Analyze_ProposesNothingWhenNoSpeedRises()
    {
        laptop.FanIsBroken = true;
        var recording = await RecordAsync();

        var findings = Analyze(recording);

        Assert.Empty(findings.Speeds);
        Assert.Null(findings.Proposal);
        var conclusion = EcEvidenceAnalysis.Conclusion(recording, findings);
        Assert.StartsWith("TMP0 held at 85–85 °C", conclusion);
        Assert.Contains("limited the CPU's power", conclusion);
    }

    [Fact]
    public async Task Conclusion_SaysTheFanAlreadyTurnedBeforeTheWork()
    {
        // As a ThinkPad X1 Carbon Gen 8 kept warm by a background scan: hot, cooling too slowly to wait for, its fan on.
        laptop.Temperature = 94;
        laptop.WarmUpSeconds = 600;
        var recording = await RecordAsync();

        var findings = Analyze(recording);

        Assert.Null(findings.Proposal);
        var conclusion = EcEvidenceAnalysis.Conclusion(recording, findings);
        Assert.StartsWith("No profile proposed: HSPD (0x84) already read", conclusion);
        Assert.Contains("cool", conclusion);
    }

    [Fact]
    public async Task Analyze_FollowsTheLoadWhenTheReferenceTemperatureHoldsStill()
    {
        // A sensor that reads one value throughout says nothing about the work: the load says more.
        var recording = await RecordAsync(reference: 50f);

        var findings = Analyze(recording);

        Assert.Equal("HSPD", Assert.Single(findings.Speeds).Field.Name);
        Assert.Contains(findings.Temperatures, finding => finding.Field.Name == "TMP0");
    }

    [Fact]
    public async Task Analyze_FindsACpuSensorThatJumpsAndACaseThatLagsBehindIt()
    {
        // The CPU's own sensor jumps by tens of degrees in a pass as the work starts, and follows the reference; the case
        // follows tens of seconds later, as the work did rather than the reference.
        laptop.WarmUpSeconds = 1;
        laptop.CaseLagSeconds = 25;
        var recording = await RecordAsync(referenceIsTheCpu: true);

        var findings = Analyze(recording);

        Assert.Contains(findings.Temperatures, finding => finding.Field.Name == "TMP0");
        Assert.Contains(findings.Temperatures, finding => finding.Field.Name == "TMP1");
        Assert.Equal(["TMP0", "TMP1"], findings.Proposal!.Temperatures.Select(temperature => temperature.Name).Order());
    }

    [Fact]
    public async Task EvidenceAndConclusion_SayWhatWasFoundAndProposed()
    {
        var recording = await RecordAsync();

        var findings = Analyze(recording);

        var text = EcEvidenceAnalysis.Evidence(recording, findings).ToArray();
        Assert.Contains(text, line => line.StartsWith("Speed: HSPD (0x84)", StringComparison.Ordinal));
        Assert.Contains(text, line => line.Contains("HFSP (0x2F) held 0x80, its automatic value throughout."));
        var conclusion = EcEvidenceAnalysis.Conclusion(recording, findings);
        Assert.StartsWith("Proposed profile: speed 84h", conclusion);
        Assert.Contains("control 2Fh", conclusion);
    }

    /// <param name="reference">The reference temperature throughout, unless <paramref name="referenceIsTheCpu"/>.</param>
    /// <param name="referenceIsTheCpu">Whether the reference is the CPU's temperature, as Windows reads it.</param>
    private Task<EcRecording> RecordAsync(EvidenceTimings? timings = null, float? reference = null, bool referenceIsTheCpu = false) =>
        EcEvidenceRecorder.RecordAsync(laptop, EcFirmware.Of(Dsdt()).ReadPlan, _ => ValueTask.FromResult(referenceIsTheCpu ? (float?)laptop.CpuTemperature() : reference), load, time, timings ?? EvidenceTimings.Default, null, Token);

    private async Task<EcEvidenceFindings> AnalyzeAsync() => Analyze(await RecordAsync());

    private static EcEvidenceFindings Analyze(EcRecording recording)
    {
        return EcEvidenceAnalysis.Analyze(recording, "Contoso Book", EcFirmware.Of(Dsdt()).Controls);
    }

    /// <summary>
    /// A laptop whose controller runs the fan from the CPU's temperature, which rises while the load runs and falls after.
    /// Laid out as <see cref="Dsdt"/> declares: TMP0 is the CPU, TMP1 the case, TMP2 reads absent and TMP3 is a clock.
    /// </summary>
    private sealed class LoadedLaptop(TimeProvider time, FakeCpuLoad load) : IEmbeddedController
    {
        private const double Idle = 45;
        private const double Loaded = 85;

        private long updated = time.GetTimestamp();

        /// <summary>Gets or sets the CPU's temperature, which follows the load.</summary>
        public double Temperature { get; set; } = Idle;

        public byte Mode { get; set; } = 0x80;

        public bool FanIsBroken { get; set; }

        public double WarmUpSeconds { get; set; } = 8;

        /// <summary>Gets or sets how slowly the case follows the CPU, or <see langword="null"/> when it reads 12 °C below it.</summary>
        public double? CaseLagSeconds { get; set; }

        private double caseTemperature = Idle - 12;

        /// <summary>Gets or sets the temperature the firmware holds the CPU at, by limiting its power, until the limit lifts.</summary>
        public double? LimitedTo { get; set; }

        /// <summary>Gets or sets how long after the load starts the power limit lifts, as a change of power mode would.</summary>
        public TimeSpan LimitLiftsAfter { get; set; } = TimeSpan.MaxValue;

        public double FanStartsAt { get; set; } = 50;

        private long? loadedSince;

        /// <summary>Gets or sets how many reads it answers before it falls silent.</summary>
        public int? AnswersFor { get; set; }

        public int Reads { get; private set; }

        public int Writes { get; private set; }

        public HashSet<byte> ReadRegisters { get; } = [];

        /// <summary>Gets the reads that get a byte meant for another reader: the nth read of a register gives the value.</summary>
        public List<(byte Register, int Read, byte Value)> StrayBytes { get; } = [];

        private readonly Dictionary<byte, int> readsOf = [];

        public int ReadBatch(ReadOnlySpan<byte> registers, Span<byte?> values) => FakeEc.ReadBatch(this, registers, values);

        public byte Read(byte register)
        {
            Reads++;
            ReadRegisters.Add(register);
            if (AnswersFor is { } answers && Reads > answers)
                throw new TimeoutException("The laptop's controller is silent.");

            readsOf[register] = readsOf.GetValueOrDefault(register) + 1;
            foreach (var stray in StrayBytes)
            {
                if (stray.Register == register && stray.Read == readsOf[register])
                    return stray.Value;
            }

            Update();
            var rpm = FanIsBroken || Temperature < FanStartsAt ? 0 : 1800 + (int)((Temperature - 50) * 80);
            return register switch
            {
                0x2F => Mode,
                0x78 => (byte)Math.Round(Temperature),
                0x79 => (byte)Math.Round(CaseLagSeconds is null ? Temperature - 12 : caseTemperature),
                0x7A => 0x80,
                0x7B => (byte)time.GetElapsedTime(0).TotalSeconds,
                0x84 => (byte)rpm,
                0x85 => (byte)(rpm >> 8),
                _ => 0x5A,
            };
        }

        /// <summary>Reads the CPU's temperature now, as a sensor outside the controller would.</summary>
        public double CpuTemperature()
        {
            Update();
            return Temperature;
        }

        public byte WriteAndReadBack(byte register, byte value)
        {
            Writes++;
            return value;
        }

        public void Dispose()
        {
        }

        private void Update()
        {
            var now = time.GetTimestamp();
            var seconds = time.GetElapsedTime(updated, now).TotalSeconds;
            updated = now;
            loadedSince = load.IsRunning ? loadedSince ?? now : null;
            var limited = loadedSince is { } since && time.GetElapsedTime(since, now) < LimitLiftsAfter;
            var target = !load.IsRunning ? Idle : limited && LimitedTo is { } limit ? limit : Loaded;
            Temperature += (target - Temperature) * (1 - Math.Exp(-seconds / WarmUpSeconds));
            if (CaseLagSeconds is { } lag)
                caseTemperature += (Temperature - 12 - caseTemperature) * (1 - Math.Exp(-seconds / lag));
        }
    }
}
