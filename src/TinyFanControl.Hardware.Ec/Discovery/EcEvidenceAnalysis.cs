using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Ec.Profiles;

namespace TinyFanControl.Hardware.Ec.Discovery;

/// <summary>A byte that held a temperature: a plausible °C that moved smoothly and followed the CPU's work.</summary>
/// <param name="Correlation">How consistently it rose and fell with the CPU's work, by rank, from -1 to 1.</param>
internal sealed record EcTemperatureFinding(EcPlannedField Field, double Correlation, int Low, int High);

/// <summary>A 16-bit field that held a fan's speed: a plausible RPM that rose with the temperatures.</summary>
/// <param name="Score">How strongly it looks like a speed; higher is stronger.</param>
/// <param name="IdleRpm">Its mean while the CPU idled first.</param>
/// <param name="LoadRpm">Its highest while the CPU worked.</param>
internal sealed record EcSpeedFinding(EcPlannedField Field, double Score, double IdleRpm, double LoadRpm);

/// <summary>What a recording says a control the firmware's code suggests held.</summary>
/// <param name="Candidate">The control, as <see cref="ControlPatterns"/> read it from the firmware's code.</param>
/// <param name="Seen">Every value it held.</param>
internal sealed record EcControlObservation(ControlCandidate Candidate, IReadOnlySet<int> Seen)
{
    /// <summary>Whether it held only the value that hands the fan back: the firmware drove the fan all along, as expected.</summary>
    public bool HeldItsAutomaticValue => Candidate.Control is { } control && Seen.Count == 1 && Seen.Contains(control.AutoValue);
}

/// <param name="Temperatures">The temperatures, best first.</param>
/// <param name="Speeds">The speeds, best first.</param>
/// <param name="MovedWithSpeed">Other fields that followed the best speed, closest first, often the controller's own duty.</param>
/// <param name="Controls">What the controls of the firmware's code held, best candidate first.</param>
/// <param name="Proposal">The profile the evidence points to, or <see langword="null"/> when no speed was found.</param>
internal sealed record EcEvidenceFindings(
    IReadOnlyList<EcTemperatureFinding> Temperatures,
    IReadOnlyList<EcSpeedFinding> Speeds,
    IReadOnlyList<EcPlannedField> MovedWithSpeed,
    IReadOnlyList<EcControlObservation> Controls,
    EcProfile? Proposal);

/// <summary>
/// Tells from a recording which fields hold temperatures and which the fan's speed, and proposes a profile. A temperature
/// is a plausible °C that moves smoothly and follows the CPU's work; a speed is a 16-bit field in a fan's range that rises
/// with the temperature that follows it best, as the firmware runs the fan from a temperature, not from the work. A control
/// the firmware's code suggests goes in the proposal only when it held its automatic value throughout.
/// </summary>
internal static class EcEvidenceAnalysis
{
    private const int MinTemperatureRange = 3;

    /// <summary>
    /// How far a temperature may jump between two passes, in °C. A CPU's own sensor jumps by 16 °C in a second and a half
    /// as its work starts; a byte that jumps further holds something else.
    /// </summary>
    private const int MaxTemperatureStep = 30;
    private const double MinTemperatureCorrelation = 0.6;

    /// <summary>How much a reading may climb while the CPU idles before it counts as a counter.</summary>
    private const double MaxIdleClimb = 2;

    /// <summary>The fastest a laptop's fan turns, in RPM; a reading beyond it is not a speed.</summary>
    public const int MaxRpm = 12_000;
    private const double MinPeakRpm = 1_000;
    /// <summary>How much a fan's speed must change, in RPM, to count as a change.</summary>
    public const double MinRise = 300;

    /// <summary>How quickly a laptop's temperatures follow its CPU's work, roughly.</summary>
    private const double ThermalLagSeconds = 20;

    /// <summary>How little a temperature may move, in °C, to count as held at one level.</summary>
    private const int MaxPlateau = 3;
    private const double MaxMedianStep = 400;
    private const double MinSpeedCorrelation = 0.5;

    private const double MinMovedCorrelation = 0.8;
    private const int MaxMoved = 5;

    /// <param name="name">What the machine is called, for the proposal.</param>
    /// <param name="controls">The controls the firmware's code suggests, best first.</param>
    public static EcEvidenceFindings Analyze(EcRecording recording, string name, IReadOnlyList<ControlCandidate> controls)
    {
        var samples = recording.Samples;
        var fields = recording.Plan.Fields;
        var observed = controls
            .Select(candidate => (Candidate: candidate, Index: IndexOf(fields, candidate.Field.Name)))
            .Where(entry => entry.Index >= 0)
            .Select(entry => new EcControlObservation(entry.Candidate, Series(samples, entry.Index).Select(value => (int)value).ToHashSet()))
            .ToArray();
        if (samples.Count < 4 || !samples.Any(sample => sample.Loaded))
            return new EcEvidenceFindings([], [], [], observed, null);

        var drives = Drives(samples);
        var firstLoaded = samples.ToList().FindIndex(sample => sample.Loaded);
        var idle = Enumerable.Range(0, firstLoaded).ToArray();
        var loaded = Enumerable.Range(0, samples.Count).Where(index => samples[index].Loaded).ToArray();

        var temperatures = new List<EcTemperatureFinding>();
        for (var index = 0; index < fields.Count; index++)
        {
            if (fields[index].Width == 8 && Temperature(fields[index], Series(samples, index), drives, idle) is { } temperature)
                temperatures.Add(temperature);
        }

        temperatures.Sort((first, second) => second.Correlation.CompareTo(first.Correlation));

        // A firmware that limits the CPU's power can hold it below the fan's threshold for minutes, then let it run when
        // the power mode changes: the fan then turns long after the work began, with the temperature. The fan follows the
        // temperature its controller watches, which may be the CPU's, quick and jumpy, rather than the smoother case.
        IReadOnlyList<double[]> heats = [.. temperatures.Select(finding => Series(samples, IndexOf(fields, finding.Field.Name))), .. drives];
        var speeds = new List<EcSpeedFinding>();
        for (var index = 0; index < fields.Count; index++)
        {
            if (fields[index].Width == 16 && Speed(fields[index], Series(samples, index), heats, idle, loaded) is { } speed)
                speeds.Add(speed);
        }

        speeds.Sort((first, second) => second.Score.CompareTo(first.Score));
        var moved = speeds.Count == 0 ? [] : MovedWith(samples, fields, speeds[0], temperatures, idle);

        EcProfile? proposal = null;
        if (speeds.Count > 0)
        {
            var control = observed.FirstOrDefault(observation => observation.HeldItsAutomaticValue)?.Candidate.Control;
            proposal = new EcProfile(
                name,
                new EcFanProfile(control, speeds[0].Field.Register, 16, RpmBigEndian: false),
                temperatures.Select(finding => new EcTemperature(finding.Field.Register, finding.Field.Name)).ToArray());
        }

        return new EcEvidenceFindings(temperatures, speeds, moved, observed, proposal);
    }

    /// <summary>What a recording and its findings say, one fact a line, for people and for a report.</summary>
    public static IEnumerable<string> Describe(EcRecording recording, EcEvidenceFindings findings)
    {
        var plan = recording.Plan;
        yield return $"Read {plan.Fields.Count} declared fields ({plan.ReadsPerPass} registers a pass) {recording.Samples.Count} times; " +
            $"left out {plan.Skipped.Count}.";
        if (recording.StoppedBecause is { } stopped)
            yield return $"Stopped early: {stopped}";

        foreach (var line in Evidence(recording, findings))
            yield return line;

        foreach (var field in findings.MovedWithSpeed)
            yield return $"Moved with the speed: {field.Name} (0x{field.Register:X2}).";

        if (findings.Proposal is not { } proposal)
        {
            if (TurningAtIdle(recording) is { } turning)
            {
                yield return $"No profile proposed: {turning.Field.Name} (0x{turning.Field.Register:X2}) already read {turning.Rpm:N0}, " +
                    "a fan's speed, while the CPU idled, so the work had no rise to show. If it is the fan, it was turning already: let the laptop " +
                    "cool down, with nothing else working, and record again.";
                yield break;
            }

            var hottest = findings.Temperatures.Count == 0 ? "" : $" The hottest temperature reached {findings.Temperatures.Max(finding => finding.High)} °C: the fan may not need to run below that.";
            yield return "No profile proposed: no field behaved like the fan's speed." + hottest;
            if (HeldWithoutTheFan(recording, findings) is { } held)
                yield return held;
            yield break;
        }

        var fan = proposal.Fan;
        yield return $"Proposed profile: speed {fan.RpmRegister:X2}h (16-bit, little-endian), " +
            (fan.Control is { } c ? $"control {c.Register:X2}h (auto 0x{c.AutoValue:X2}, {c.Levels.Count} levels)" : "no control") +
            $", temperatures {string.Join(", ", proposal.Temperatures.Select(temperature => $"{temperature.Name} {temperature.Register:X2}h"))}.";
    }

    /// <summary>
    /// What the reads found that a device's profile keeps, for whoever reviews it: how long the CPU worked, the speeds,
    /// the temperatures and what the controls held. One fact a line, as <see cref="Describe"/> says them too.
    /// </summary>
    public static IEnumerable<string> Evidence(EcRecording recording, EcEvidenceFindings findings)
    {
        var loaded = recording.Samples.Where(sample => sample.Loaded).ToArray();
        if (loaded.Length > 0)
            yield return $"The CPU worked for {(loaded[^1].Elapsed - loaded[0].Elapsed).TotalSeconds:N0} s.";

        foreach (var speed in findings.Speeds)
            yield return $"Speed: {speed.Field.Name} (0x{speed.Field.Register:X2}), {speed.IdleRpm:N0} RPM idle, up to {speed.LoadRpm:N0} RPM under load, score {speed.Score:N2}.";

        foreach (var temperature in findings.Temperatures)
            yield return $"Temperature: {temperature.Field.Name} (0x{temperature.Field.Register:X2}), {temperature.Low}–{temperature.High} °C, follows the CPU {temperature.Correlation:N2}.";

        foreach (var control in findings.Controls)
        {
            var seen = string.Join(", ", control.Seen.Order().Select(value => $"0x{value:X2}"));
            yield return $"Control from the firmware's code: {control.Candidate.Pattern} {control.Candidate.Field.Name} (0x{control.Candidate.Field.Offset:X2}) held {seen}" +
                (control.HeldItsAutomaticValue ? ", its automatic value throughout." : ".");
        }
    }

    /// <summary>
    /// The 16-bit field that read most like a turning fan while the CPU idled first, or <see langword="null"/>: one in a
    /// fan's range that wavered, as a measured speed does, where a constant would hold still.
    /// </summary>
    private static (EcPlannedField Field, double Rpm)? TurningAtIdle(EcRecording recording)
    {
        var samples = recording.Samples;
        var idle = samples.TakeWhile(sample => !sample.Loaded).Count();
        if (idle == 0)
            return null;

        var fields = recording.Plan.Fields;
        return Enumerable.Range(0, fields.Count)
            .Where(index => fields[index].Width == 16)
            .Select(index => (Field: fields[index], Values: Series(samples, index)[..idle]))
            .Where(field => field.Values.Distinct().Count() > 1)
            .Select(field => (field.Field, Rpm: Median.Of(field.Values)))
            .Where(field => field.Rpm is >= MinPeakRpm and <= MaxRpm)
            .Cast<(EcPlannedField Field, double Rpm)?>()
            .MaxBy(field => field!.Value.Rpm);
    }

    /// <summary>
    /// Tells when the hottest temperature stopped rising for the second half of the CPU's work: the firmware held it
    /// there, most likely by limiting the CPU's power to keep the fan off, as a laptop's quiet or balanced mode does.
    /// </summary>
    private static string? HeldWithoutTheFan(EcRecording recording, EcEvidenceFindings findings)
    {
        if (findings.Temperatures.Count == 0)
            return null;

        var hottest = findings.Temperatures.MaxBy(finding => finding.High)!;
        var samples = recording.Samples;
        var index = recording.Plan.Fields.ToList().IndexOf(hottest.Field);
        var loaded = Enumerable.Range(0, samples.Count).Where(sample => samples[sample].Loaded).ToArray();
        var late = loaded[(loaded.Length / 2)..];
        if (index < 0 || late.Length < 10)
            return null;

        var values = Series(samples, index);
        var (low, high) = (late.Min(sample => values[sample]), late.Max(sample => values[sample]));
        var lasted = samples[late[^1]].Elapsed - samples[late[0]].Elapsed;
        return high - low > MaxPlateau
            ? null
            : $"{hottest.Field.Name} held at {low}–{high} °C for the last {lasted.TotalSeconds:N0} s of work: " +
              "the firmware likely limited the CPU's power instead of running the fan. A performance power mode may let it run.";
    }

    /// <param name="drives">What a temperature may follow (<see cref="Drives"/>): it is scored by the one it follows best.</param>
    private static EcTemperatureFinding? Temperature(EcPlannedField field, double[] values, IReadOnlyList<double[]> drives, int[] idle)
    {
        var (low, high) = (values.Min(), values.Max());
        if (low < 1 || high > TemperatureSensor.MaxTemperature || high - low < MinTemperatureRange || MaxStep(values) > MaxTemperatureStep ||
            ClimbsWhileIdle(values, idle, MaxIdleClimb))
        {
            return null;
        }

        var correlation = drives.Max(drive => RankCorrelation(values, drive));
        return correlation >= MinTemperatureCorrelation ? new EcTemperatureFinding(field, correlation, (int)low, (int)high) : null;
    }

    /// <param name="heats">What the fan may follow: the temperatures found, and how one would follow the CPU's work. It is
    /// scored by the one it follows best.</param>
    private static EcSpeedFinding? Speed(EcPlannedField field, double[] values, IReadOnlyList<double[]> heats, int[] idle, int[] loaded)
    {
        if (values.Max() > MaxRpm || values.Max() < MinPeakRpm || idle.Length == 0 || loaded.Length == 0)
            return null;

        var before = idle.Average(index => values[index]);
        var during = loaded.Max(index => values[index]);
        if (during - before < RiseFrom(before))
            return null;

        var medianStep = MedianStep(values);
        var correlation = heats.Max(heat => Correlation(values, heat));
        if (medianStep > MaxMedianStep || correlation < MinSpeedCorrelation || ClimbsWhileIdle(values, idle, MinRise))
            return null;

        var fineness = values.Distinct().Count() / (double)values.Length;
        return new EcSpeedFinding(field, correlation + 0.5 * fineness - medianStep / 1000, before, during);
    }

    private static List<EcPlannedField> MovedWith(
        IReadOnlyList<EcEvidenceSample> samples,
        IReadOnlyList<EcPlannedField> fields,
        EcSpeedFinding speed,
        IReadOnlyList<EcTemperatureFinding> temperatures,
        int[] idle)
    {
        var rpm = Series(samples, IndexOf(fields, speed.Field.Name));
        var moved = new List<(EcPlannedField Field, double Correlation)>();
        for (var index = 0; index < fields.Count; index++)
        {
            if (fields[index] == speed.Field || temperatures.Any(finding => finding.Field == fields[index]))
                continue;

            var values = Series(samples, index);
            if (values.Max() - values.Min() < 2 || ClimbsWhileIdle(values, idle, MaxIdleClimb))
                continue;

            var correlation = Math.Abs(Correlation(values, rpm));
            if (correlation >= MinMovedCorrelation)
                moved.Add((fields[index], correlation));
        }

        return moved.OrderByDescending(entry => entry.Correlation).Take(MaxMoved).Select(entry => entry.Field).ToList();
    }

    /// <summary>
    /// What a temperature is compared with, the one it follows best first: the reference temperature when every sample has
    /// one and it moved, and how a temperature would follow the CPU's work. A laptop warms up and cools down over tens of
    /// seconds, so whether the CPU was working at that moment would understate how closely a real temperature follows it.
    /// The CPU's own sensor follows the reference; the case's lags behind, as the model does. A reference that held still
    /// is a sensor that didn't follow the work, and would leave nothing to compare with.
    /// </summary>
    private static IReadOnlyList<double[]> Drives(IReadOnlyList<EcEvidenceSample> samples)
    {
        var lag = Lag(samples);
        return samples.All(sample => sample.Reference is not null) &&
            samples.Max(sample => sample.Reference!.Value) - samples.Min(sample => sample.Reference!.Value) >= MinTemperatureRange
            ? [samples.Select(sample => (double)sample.Reference!.Value).ToArray(), lag]
            : [lag];
    }

    /// <summary>How a temperature would follow the CPU's work, from 0 to 1, warming and cooling over <see cref="ThermalLagSeconds"/>.</summary>
    private static double[] Lag(IReadOnlyList<EcEvidenceSample> samples)
    {
        var drive = new double[samples.Count];
        double warmth = 0;
        for (var index = 0; index < samples.Count; index++)
        {
            var seconds = index == 0 ? 0 : (samples[index].Elapsed - samples[index - 1].Elapsed).TotalSeconds;
            var target = samples[index - (index == 0 ? 0 : 1)].Loaded ? 1 : 0;
            warmth += (target - warmth) * (1 - Math.Exp(-seconds / ThermalLagSeconds));
            drive[index] = warmth;
        }

        return drive;
    }

    /// <summary>Whether a 16-bit value reads a fan's speed that it didn't before, when it read at most <paramref name="before"/>.</summary>
    public static bool IsSpinningFrom(double before, double now) =>
        now is >= MinPeakRpm and <= MaxRpm && now - before >= RiseFrom(before);

    /// <summary>How much a fan's speed must rise from <paramref name="before"/> to count as speeding up.</summary>
    private static double RiseFrom(double before) => Math.Max(MinRise, before * 0.2);

    /// <summary>
    /// Tells a counter, such as a clock, from a reading: a counter climbs while the CPU still idles, when a temperature or
    /// a fan's speed holds or falls.
    /// </summary>
    private static bool ClimbsWhileIdle(double[] values, int[] idle, double by) =>
        idle.Length >= 2 && values[idle[^1]] - values[idle[0]] > by;

    private static int IndexOf(IReadOnlyList<EcPlannedField> fields, string name)
    {
        for (var index = 0; index < fields.Count; index++)
        {
            if (fields[index].Name == name)
                return index;
        }

        return -1;
    }

    /// <summary>
    /// A field's readings, each the median of itself and its neighbours. Windows' own driver talks to the controller
    /// without taking the bus mutex, so now and then one read gets a byte meant for the other reader (0.07 % of the reads
    /// on a ThinkPad X1 Carbon Gen 8): alone, it must not pass for a fan that turned, nor spoil a temperature.
    /// </summary>
    private static double[] Series(IReadOnlyList<EcEvidenceSample> samples, int index)
    {
        var raw = samples.Select(sample => (double)sample.Values[index]).ToArray();
        if (raw.Length < 3)
            return raw;

        var smooth = new double[raw.Length];
        for (var at = 0; at < raw.Length; at++)
        {
            var from = Math.Clamp(at - 1, 0, raw.Length - 3);
            smooth[at] = Median.Of(raw[from], raw[from + 1], raw[from + 2]);
        }

        return smooth;
    }

    private static double MaxStep(double[] values) => Steps(values).DefaultIfEmpty(0).Max();

    private static double MedianStep(double[] values) => values.Length < 2 ? 0 : Median.Of(Steps(values));

    private static IEnumerable<double> Steps(double[] values)
    {
        for (var index = 1; index < values.Length; index++)
            yield return Math.Abs(values[index] - values[index - 1]);
    }

    /// <summary>
    /// Spearman's correlation: Pearson's over ranks, so how consistently one rises when the other does, however unevenly. A
    /// firmware that holds the CPU at one temperature for minutes and then lets it climb, when its power mode changes,
    /// leaves a temperature that rises with the work but not in step with any one curve.
    /// </summary>
    private static double RankCorrelation(double[] first, double[] second) => Correlation(Ranks(first), Ranks(second));

    /// <summary>Each value's rank, from 0; equal values share the mean of their ranks.</summary>
    private static double[] Ranks(double[] values)
    {
        var order = Enumerable.Range(0, values.Length).OrderBy(index => values[index]).ToArray();
        var ranks = new double[values.Length];
        for (var start = 0; start < order.Length;)
        {
            var end = start;
            while (end + 1 < order.Length && values[order[end + 1]] == values[order[start]])
                end++;

            for (var at = start; at <= end; at++)
                ranks[order[at]] = (start + end) / 2.0;

            start = end + 1;
        }

        return ranks;
    }

    /// <summary>Pearson's correlation; 0 when either doesn't vary.</summary>
    private static double Correlation(double[] first, double[] second)
    {
        var (meanX, meanY) = (first.Average(), second.Average());
        double covariance = 0, varianceX = 0, varianceY = 0;
        for (var index = 0; index < first.Length; index++)
        {
            var (x, y) = (first[index] - meanX, second[index] - meanY);
            covariance += x * y;
            varianceX += x * x;
            varianceY += y * y;
        }

        return varianceX == 0 || varianceY == 0 ? 0 : covariance / Math.Sqrt(varianceX * varianceY);
    }
}
