using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Ec.Transport;

namespace TinyFanControl.Hardware.Ec.Discovery;

/// <summary>How long firmware-assisted reads watch, and how gently they read.</summary>
/// <param name="Idle">How long the CPU idles first, for a baseline.</param>
/// <param name="IdleLimit">How long it idles at most, while the readings still fall from earlier work.</param>
/// <param name="Load">How long the CPU works at least, so that temperatures rise.</param>
/// <param name="LoadLimit">How long it works at most, when no field starts to turn like a fan before.</param>
/// <param name="AfterResponse">How much longer it works once a field turns like a fan, so that the speed settles.</param>
/// <param name="CoolDown">How long the CPU idles after, so that they fall again.</param>
/// <param name="SampleEvery">How often a pass over the plan starts, however long the one before took.</param>
/// <param name="ReadSpacing">How long it pauses after every few fields, so that the controller keeps time for its own work.</param>
internal sealed record EvidenceTimings(
    TimeSpan Idle,
    TimeSpan IdleLimit,
    TimeSpan Load,
    TimeSpan LoadLimit,
    TimeSpan AfterResponse,
    TimeSpan CoolDown,
    TimeSpan SampleEvery,
    TimeSpan ReadSpacing)
{
    /// <summary>
    /// A minute when the fan turns on early; three and a half when it never does; up to three more first, while a laptop
    /// cools from earlier work.
    /// </summary>
    public static EvidenceTimings Default { get; } = new(
        Idle: TimeSpan.FromSeconds(10),
        IdleLimit: TimeSpan.FromMinutes(3),
        Load: TimeSpan.FromSeconds(40),
        LoadLimit: TimeSpan.FromMinutes(3),
        AfterResponse: TimeSpan.FromSeconds(15),
        CoolDown: TimeSpan.FromSeconds(15),
        SampleEvery: TimeSpan.FromSeconds(1),
        ReadSpacing: TimeSpan.FromMilliseconds(5));
}

/// <summary>One pass over the plan.</summary>
/// <param name="Elapsed">When it started, from the start of the recording.</param>
/// <param name="Loaded">Whether the CPU was being made to work.</param>
/// <param name="Reference">A temperature that follows the CPU's work, or <see langword="null"/>.</param>
/// <param name="Values">Each planned field's value, in the plan's order.</param>
internal sealed record EcEvidenceSample(TimeSpan Elapsed, bool Loaded, float? Reference, int[] Values);

/// <param name="Plan">What was read.</param>
/// <param name="Samples">Every complete pass, in order.</param>
/// <param name="StoppedBecause">Why it stopped before its time, or <see langword="null"/> when it didn't.</param>
internal sealed record EcRecording(EcReadPlan Plan, IReadOnlyList<EcEvidenceSample> Samples, string? StoppedBecause);

/// <summary>
/// Reads the fields of an <see cref="EcReadPlan"/> about once a second while the CPU idles, works and cools down. The
/// work lasts until a 16-bit field starts to turn like a fan, within limits: a quiet laptop may not run its fan for the
/// first minute. It never writes: the controller it is given is wrapped so that a write throws. At the first field that
/// doesn't answer, it stops, keeping what it read.
/// </summary>
internal static class EcEvidenceRecorder
{
    /// <summary>How many passes in a row a field must read a fan's speed for the fan to count as turning.</summary>
    private const int SpinningFor = 3;

    /// <summary>How many passes a median takes, when telling whether the readings still fall before the work.</summary>
    private const int SettleWindow = 5;

    /// <summary>How many fields it reads between two pauses of <see cref="EvidenceTimings.ReadSpacing"/>.</summary>
    private const int FieldsBetweenPauses = 8;

    public static async Task<EcRecording> RecordAsync(
        IEmbeddedController controller,
        EcReadPlan plan,
        Func<CancellationToken, ValueTask<float?>> referenceTemperature,
        ICpuLoad load,
        TimeProvider time,
        EvidenceTimings timings,
        IProgress<DiscoveryProgress>? progress,
        CancellationToken cancellationToken)
    {
        var reader = new ReadOnly(controller);
        var samples = new List<EcEvidenceSample>();
        var start = time.GetTimestamp();
        string? stopped = null;

        // One pass, then the wait before the next; false once a field didn't answer.
        async Task<bool> PassAsync(bool loaded, string phase, float done, string text)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var passStart = time.GetTimestamp();
            var elapsed = time.GetElapsedTime(start, passStart);
            var reference = await ReadReferenceAsync(referenceTemperature, cancellationToken).ConfigureAwait(false);
            var values = new int[plan.Fields.Count];
            for (var index = 0; index < plan.Fields.Count; index++)
            {
                var field = plan.Fields[index];
                if (Read(reader, field) is not { } value)
                {
                    stopped = $"{field.Name} (0x{field.Register:X2}) didn't answer, so reading stopped.";
                    return false;
                }

                values[index] = value;
                if ((index + 1) % FieldsBetweenPauses == 0)
                    await Task.Delay(timings.ReadSpacing, time, cancellationToken).ConfigureAwait(false);
            }

            samples.Add(new EcEvidenceSample(elapsed, loaded, reference, values));
            progress?.Report(new DiscoveryProgress(phase, Math.Clamp(done, 0f, 1f), text));
            if (timings.SampleEvery - time.GetElapsedTime(passStart) is { Ticks: > 0 } rest)
                await Task.Delay(rest, time, cancellationToken).ConfigureAwait(false);

            return true;
        }

        // A baseline taken while the laptop still cools from earlier work, its fan still turning, hides the rise the work
        // brings: the CPU idles on until nothing falls any more.
        while (time.GetElapsedTime(start) is var idling &&
               (idling < timings.Idle || (idling < timings.IdleLimit && StillFalling(plan, samples))))
        {
            var (done, text) = idling < timings.Idle
                ? (0.1f * (float)(idling / timings.Idle), "Reading the fan's fields while the CPU idles")
                : (0.1f, "Waiting for the laptop to cool down from earlier work");
            if (!await PassAsync(false, "Idle", done, text).ConfigureAwait(false))
                return new EcRecording(plan, samples, stopped);
        }

        var idleSamples = samples.Count;
        var loadStart = time.GetTimestamp();
        TimeSpan? respondedAt = null;
        using (load.Start())
        {
            while (time.GetElapsedTime(loadStart) is var working && working < timings.LoadLimit &&
                   !(working >= timings.Load && respondedAt is { } at && working >= at + timings.AfterResponse))
            {
                var text = respondedAt is null
                    ? "Making the CPU work, until the fan speeds up"
                    : "The fan speeds up: letting its speed settle";
                var done = 0.1f + 0.75f * (float)(working / timings.LoadLimit);
                if (!await PassAsync(true, "Load", done, text).ConfigureAwait(false))
                    return new EcRecording(plan, samples, stopped);

                if (respondedAt is null && FanResponded(plan, samples, idleSamples))
                    respondedAt = time.GetElapsedTime(loadStart);
            }
        }

        var coolStart = time.GetTimestamp();
        while (time.GetElapsedTime(coolStart) < timings.CoolDown)
        {
            var done = 0.85f + 0.15f * (float)(time.GetElapsedTime(coolStart) / timings.CoolDown);
            if (!await PassAsync(false, "Cool-down", done, "Reading the fan's fields while the CPU cools down").ConfigureAwait(false))
                return new EcRecording(plan, samples, stopped);
        }

        return new EcRecording(plan, samples, null);
    }

    /// <summary>
    /// Whether a 16-bit field has read a fan's speed for the last <see cref="SpinningFor"/> passes, one it didn't read while
    /// the CPU idled. A single pass isn't enough: now and then a read gets a byte meant for Windows' own driver.
    /// </summary>
    private static bool FanResponded(EcReadPlan plan, List<EcEvidenceSample> samples, int idleSamples)
    {
        if (idleSamples == 0 || samples.Count - idleSamples < SpinningFor)
            return false;

        for (var index = 0; index < plan.Fields.Count; index++)
        {
            if (plan.Fields[index].Width != 16)
                continue;

            var idleMedian = Median.Of(samples.Take(idleSamples).Select(sample => (double)sample.Values[index]));
            if (samples.TakeLast(SpinningFor).All(sample => EcEvidenceAnalysis.IsSpinningFrom(idleMedian, sample.Values[index])))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a field still falls: its median over the last <see cref="SettleWindow"/> passes is lower than over the
    /// passes before by more than a reading wavers, a degree for a byte or a fan's change of speed for a word. Medians,
    /// so that a byte meant for another reader doesn't count. Until there are passes enough to tell, it may still fall.
    /// </summary>
    private static bool StillFalling(EcReadPlan plan, List<EcEvidenceSample> samples)
    {
        if (samples.Count < 2 * SettleWindow)
            return true;

        var earlier = samples[^(2 * SettleWindow)..^SettleWindow];
        var latest = samples[^SettleWindow..];
        for (var index = 0; index < plan.Fields.Count; index++)
        {
            var before = Median.Of(earlier.Select(sample => (double)sample.Values[index]));
            var now = Median.Of(latest.Select(sample => (double)sample.Values[index]));
            if (before - now > (plan.Fields[index].Width == 16 ? EcEvidenceAnalysis.MinRise : 1))
                return true;
        }

        return false;
    }

    private static int? Read(IEmbeddedController controller, EcPlannedField field) => field.Width == 16
        ? EcRegisters.TryReadWord(controller, field.Register, bigEndian: false)
        : EcRegisters.TryRead(controller, field.Register);

    private static async ValueTask<float?> ReadReferenceAsync(Func<CancellationToken, ValueTask<float?>> read, CancellationToken cancellationToken)
    {
        try
        {
            return await read(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The controller, for reading only.</summary>
    private sealed class ReadOnly(IEmbeddedController controller) : IEmbeddedController
    {
        public byte Read(byte register) => controller.Read(register);

        public int ReadBatch(ReadOnlySpan<byte> registers, Span<byte?> values) => controller.ReadBatch(registers, values);

        public byte WriteAndReadBack(byte register, byte value) =>
            throw new InvalidOperationException("Firmware-assisted reads never write to the embedded controller.");

        public void Dispose()
        {
        }
    }
}
