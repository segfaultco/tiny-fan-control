using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec.Transport;

namespace TinyFanControl.Hardware.Ec.Discovery;

/// <summary>
/// How long a test of a fan control waits. <see cref="Default"/> keeps it under twelve minutes: nine levels that each take
/// as long as they may still fit.
/// </summary>
/// <param name="SampleEvery">How often the fan's speed is read while it rises or settles.</param>
/// <param name="RiseWithin">How long the fan may take to speed up after a test runs it at full speed.</param>
/// <param name="SettleAtLeast">
/// How long each level a test writes runs before its speed may count as steady. A ThinkPad's controller lowers the fan in
/// steps it holds for seconds, so a short run of reads alike can be one of those steps rather than the level.
/// </param>
/// <param name="SettleLimit">
/// How long each level a test writes may take to reach a steady speed. A fan slows down for tens of seconds after full
/// speed, and a level read before it settled would look faster than it is.
/// </param>
/// <param name="TestLimit">How long a whole test may take before it gives up and hands the fan back.</param>
internal sealed record DiscoveryTimings(
    TimeSpan SampleEvery,
    TimeSpan RiseWithin,
    TimeSpan SettleAtLeast,
    TimeSpan SettleLimit,
    TimeSpan TestLimit)
{
    public static DiscoveryTimings Default { get; } = new(
        SampleEvery: TimeSpan.FromSeconds(1),
        RiseWithin: TimeSpan.FromSeconds(10),
        SettleAtLeast: TimeSpan.FromSeconds(20),
        SettleLimit: TimeSpan.FromSeconds(60),
        TestLimit: TimeSpan.FromMinutes(12));
}

/// <summary>
/// Tests a fan control: runs the fan at full speed and checks that its speed rises clearly, then writes each level and
/// measures the speed it settles at. Once a write was attempted it always tries to restore firmware control.
/// It writes only through <see cref="EcControlWriter"/>.
/// </summary>
/// <remarks>
/// Nothing else may drive the fan while it runs, or the speeds it measures mean nothing. So nothing else cools the laptop
/// either, and the lowest level can stop the fan: the test ends once the CPU gets too hot, or its temperature can't be read.
/// </remarks>
internal static class GuardedTest
{
    /// <summary>
    /// The CPU temperature, in °C, that ends a test: about where CPUs start to slow themselves down, and far above what one
    /// that idles reaches.
    /// </summary>
    public const float MaxCpuTemperatureC = 95f;

    private const double MinRiseRatio = 1.2;
    private const double MinRiseRpm = 400;

    /// <summary>
    /// How far above the level below it, in percent, a level sits when it measured no faster: the levels' percentages must
    /// rise, and every level the control has is kept.
    /// </summary>
    private const float LevelNudge = 0.1f;

    private const int BaselineReads = 3;

    /// <summary>
    /// How many reads in a row must agree for a speed to count as steady, and with as many before them: a controller that
    /// lowers the fan in steps holds each for seconds. The level's speed is the median of the last ones.
    /// </summary>
    private const int SteadyReads = 5;

    /// <summary>How far steady reads may spread, in RPM or as a share of the speed, whichever is more.</summary>
    private const double SteadyRpm = 60;
    private const double SteadyShare = 0.04;

    /// <param name="cpuTemperature">Reads the hottest CPU temperature, in °C, or <see langword="null"/> when it can't.</param>
    /// <returns>How it went, and the profile with the measured levels when it passed.</returns>
    public static async Task<(DiscoveryTestOutcome Outcome, EcProfile? Tested)> RunAsync(
        int candidate,
        IEmbeddedController controller,
        EcProfile profile,
        Func<CancellationToken, ValueTask<float?>> cpuTemperature,
        IEcStore store,
        TimeProvider time,
        DiscoveryTimings timings,
        IProgress<DiscoveryProgress>? progress,
        CancellationToken cancellationToken)
    {
        var control = profile.Fan.Control ?? throw new InvalidOperationException("The profile has no control to test.");
        var writer = new EcControlWriter(controller, control);
        var start = time.GetTimestamp();
        var measured = new List<DiscoveryLevelSpeed>();
        string summary;
        EcProfile? tested = null;
        var wrote = false;

        async Task WaitAsync(TimeSpan delay)
        {
            if (time.GetElapsedTime(start) + delay > timings.TestLimit)
                throw new TestLimitException();

            await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
            await ThrowIfTooHotAsync().ConfigureAwait(false);
        }

        // After every wait, so also right before the first write.
        async Task ThrowIfTooHotAsync()
        {
            var consequence = wrote ? "so the test stopped." : "so the test didn't start. Nothing was written.";
            if (await cpuTemperature(cancellationToken).ConfigureAwait(false) is not { } temperature)
                throw new TestFailedException($"The CPU's temperature couldn't be read, {consequence}");
            if (temperature >= MaxCpuTemperatureC)
                throw new TestFailedException($"The CPU reached {temperature:0} °C, {consequence} Let the laptop cool down before you test again.");
        }

        void Report(string text, float done) =>
            progress?.Report(new DiscoveryProgress("Test", Math.Clamp(done, 0f, 1f), text, Writing: wrote));

        // A read far beyond any fan's speed is a byte meant for Windows' own driver, not a speed.
        float? Speed() => profile.Fan.TryReadSpeed(controller) is { } rpm && rpm <= EcEvidenceAnalysis.MaxRpm ? rpm : null;

        async Task<float?> SettledSpeedAsync()
        {
            var reads = new List<double>();
            var waited = TimeSpan.Zero;
            do
            {
                await WaitAsync(timings.SampleEvery);
                waited += timings.SampleEvery;
                if (Speed() is { } rpm)
                    reads.Add(rpm);
            }
            while (waited < timings.SettleLimit && (waited < timings.SettleAtLeast || !Steady(reads)));

            return reads.Count == 0 ? null : (float)Median.Of(reads.TakeLast(SteadyReads));
        }

        var handedBack = true;
        var cancelled = false;
        try
        {
            Report("Reading the fan's speed before the test", 0f);
            var baseline = new List<float>();
            for (var read = 0; read < BaselineReads; read++)
            {
                if (Speed() is { } rpm)
                    baseline.Add(rpm);

                await WaitAsync(timings.SampleEvery);
            }

            if (baseline.Count == 0)
                throw new TestFailedException("The fan's speed couldn't be read, so the test didn't start.");

            var before = baseline.Average();
            var full = control.FullValue ?? control.Levels[^1].Value;
            cancellationToken.ThrowIfCancellationRequested();
            if (controller.Read(control.Register) != control.AutoValue)
                throw new TestFailedException("The control didn't match the expected automatic setting. Nothing was written.");

            async Task<float?> RiseToFullAsync(double from)
            {
                writer.Write(full);
                var waited = TimeSpan.Zero;
                while (waited < timings.RiseWithin)
                {
                    await WaitAsync(timings.SampleEvery);
                    waited += timings.SampleEvery;
                    if (Speed() is { } rpm && rpm >= from * MinRiseRatio && rpm >= from + MinRiseRpm)
                        return rpm;
                }

                return null;
            }

            store.PersistTestMark(new EcTestMark(control.Register, control.AutoValue));
            wrote = true;
            Report("Running the fan at full speed", 0.1f);
            var from = before;
            var risen = await RiseToFullAsync(from);
            string? slowedFirst = null;
            if (risen is null)
            {
                // A laptop still warm from work may run its fan close to full speed already, so it can't clearly speed up.
                // The lowest level slows it, and full speed must then raise it again: a fan that only winds down as the
                // laptop cools wouldn't.
                Report("Slowing the fan to its lowest level", 0.15f);
                writer.Write(control.Levels[0].Value);
                from = await SettledSpeedAsync() ?? before;
                slowedFirst = $"The fan already ran at {before:N0} RPM, so the test slowed it to its lowest level first. ";
                Report("Running the fan at full speed again", 0.2f);
                risen = await RiseToFullAsync(from);
            }

            if (risen is null)
            {
                throw new TestFailedException(
                    $"{slowedFirst}The fan didn't speed up enough from {from:N0} RPM within {timings.RiseWithin.TotalSeconds:0} seconds of the full speed request.");
            }

            for (var index = 0; index < control.Levels.Count; index++)
            {
                var level = control.Levels[index];
                Report($"Measuring level {level.Label}", 0.25f + 0.7f * index / control.Levels.Count);
                cancellationToken.ThrowIfCancellationRequested();
                writer.Write(level.Value);
                measured.Add(new DiscoveryLevelSpeed(level.Label, await SettledSpeedAsync()));
            }

            tested = Measured(profile, control, measured);
            summary = tested is null
                ? "The fan's speed rose at full speed, but it couldn't be read at every level."
                : $"{slowedFirst}The fan went from {from:N0} RPM to {risen:N0} RPM at full speed. The test measured each of its {tested.Fan.Control!.Levels.Count} levels.";
        }
        catch (TestLimitException)
        {
            summary = $"The test would have taken longer than {Describe(timings.TestLimit)}, so it stopped.";
        }
        catch (TestFailedException failed)
        {
            summary = failed.Message;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
            summary = "The test was cancelled.";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            summary = $"The test failed: {exception.Message}";
        }
        finally
        {
            if (wrote)
            {
                handedBack = TryHandBack(writer);
                if (handedBack) store.ClearTestMark();
            }
        }

        // A failed hand-back needs to reach the user even if they cancelled the test.
        if (cancelled && handedBack)
            cancellationToken.ThrowIfCancellationRequested();
        if (!handedBack)
            summary += " The fan couldn't be handed back to the firmware: restart the computer if it stays at one speed.";

        wrote = false;
        Report("Done", 1f);
        var passed = tested is not null && handedBack;
        return (new DiscoveryTestOutcome(candidate, passed, summary, measured, handedBack), passed ? tested : null);
    }

    /// <summary>A length of time as people say it: "3 minutes" or "20 s".</summary>
    public static string Describe(TimeSpan length) =>
        length.TotalSeconds % 60 == 0 && length.TotalMinutes >= 1
            ? $"{length.TotalMinutes:0} minute{(length.TotalMinutes == 1 ? "" : "s")}"
            : $"{length.TotalSeconds:0} s";

    /// <summary>Whether the last <see cref="SteadyReads"/> reads agree, so that the fan holds its speed.</summary>
    private static bool Steady(List<double> reads)
    {
        if (reads.Count < 2 * SteadyReads)
            return false;

        var last = reads.TakeLast(SteadyReads).ToArray();
        var before = reads.Skip(reads.Count - 2 * SteadyReads).Take(SteadyReads).ToArray();
        var (now, then) = (Median.Of(last), Median.Of(before));
        var tolerance = Math.Max(SteadyRpm, Math.Max(now, then) * SteadyShare);
        return last.Max() - last.Min() <= tolerance && Math.Abs(now - then) <= tolerance;
    }

    /// <summary>Writes the value that hands the fan back, which the writer reads back, even after the controller failed.</summary>
    private static bool TryHandBack(EcControlWriter writer)
    {
        try
        {
            writer.Write(writer.Control.AutoValue);
            return true;
        }
        catch (Exception exception) when (exception is TimeoutException or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// The profile with every level the control has, each at its share of the fastest speed measured. A level that measured
    /// no faster than the one below it, as the lowest levels of a fan that stops can, sits <see cref="LevelNudge"/> above
    /// it. Gives <see langword="null"/> when a level's speed couldn't be read.
    /// </summary>
    private static EcProfile? Measured(EcProfile profile, EcFanControl control, List<DiscoveryLevelSpeed> measured)
    {
        if (measured.Count != control.Levels.Count || measured.Any(level => level.Rpm is null))
            return null;

        var fastest = measured.Max(level => level.Rpm!.Value);
        if (fastest <= 0)
            return null;

        var percents = new float[measured.Count];
        for (var index = 0; index < percents.Length; index++)
        {
            var percent = Math.Clamp(measured[index].Rpm!.Value / fastest * 100f, 0f, 100f);
            percents[index] = index == 0 ? percent : Math.Max(percent, percents[index - 1] + LevelNudge);
        }

        // Levels nudged past the fastest one come back under 100 %, still rising.
        for (var index = percents.Length - 1; index >= 0; index--)
            percents[index] = Math.Min(percents[index], 100f - ((percents.Length - 1 - index) * LevelNudge));

        var testedControl = control with
        {
            Levels = control.Levels.Select((level, index) => level with { Percent = percents[index] }).ToArray(),
        };
        return testedControl.Problem() is null ? profile.WithControl(testedControl) : null;
    }

    private sealed class TestLimitException : Exception;

    private sealed class TestFailedException(string message) : Exception(message);
}
