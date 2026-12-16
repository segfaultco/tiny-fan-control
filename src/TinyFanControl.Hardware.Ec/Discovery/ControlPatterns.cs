using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec.Profiles;

namespace TinyFanControl.Hardware.Ec.Discovery;

/// <summary>A field that the firmware's code uses as a fan control might be, and how it would be driven.</summary>
/// <param name="Field">The field.</param>
/// <param name="Pattern">The layout it fits, e.g. "mode byte".</param>
/// <param name="Control">How to drive it, or <see langword="null"/> when no value is known to hand it back.</param>
/// <param name="Score">How strongly the firmware's code supports it; higher is stronger.</param>
/// <param name="Evidence">What the firmware's code does with it, for people.</param>
internal sealed record ControlCandidate(EcField Field, string Pattern, EcFanControl? Control, int Score, string Evidence)
{
    /// <summary>Gets whether it can be tested: only a control with a value that hands the fan back can.</summary>
    public bool CanBeTested => Control is not null;
}

/// <summary>
/// The ways fan controls are commonly laid out, as data rather than as code for a vendor. Each is recognized by the
/// constants the firmware's own code stores into a byte of the embedded controller and compares it with.
/// </summary>
internal static class ControlPatterns
{
    private const int LevelCount = 8;
    private const long ModeAutoBit = 0x80;
    private const long ModeFullSpeed = 0x40;

    /// <summary>Ranks every byte that fits a pattern, strongest evidence first.</summary>
    public static IReadOnlyList<ControlCandidate> Rank(IReadOnlyDictionary<string, EcFieldConstants> uses) =>
        uses.Values
            .Where(use => use.Field is { Bit: 0, Width: 8, Offset: >= 0 and <= 0xFF } && use.Written.Count > 0)
            .SelectMany(use => new[] { ModeByte(use), PercentByte(use), PwmByte(use) })
            .OfType<ControlCandidate>()
            .OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => candidate.CanBeTested)
            .ThenBy(candidate => candidate.Field.Offset)
            .ToArray();

    /// <summary>
    /// A mode byte: a value with bit 7 set hands the fan back, small values 0–7 are levels, and 0x40 runs it at full speed.
    /// Only the complete 0–7 range with a single, unambiguous auto value can be tested.
    /// </summary>
    private static ControlCandidate? ModeByte(EcFieldConstants use)
    {
        var autos = use.Written.Where(value => value is >= ModeAutoBit and <= 0xFF).ToArray();
        var levels = use.Written.Where(value => value is >= 0 and < LevelCount).ToArray();
        if (autos.Length == 0 || levels.Length == 0 || use.Written.Contains(100))
            return null;

        var auto = (byte)(autos.Contains(ModeAutoBit) ? ModeAutoBit : autos.Min());
        var hasFull = use.Written.Contains(ModeFullSpeed) || use.Compared.Contains(ModeFullSpeed);
        var values = Enumerable.Range(0, LevelCount).Select(level => ((byte)level, level.ToString())).ToList();
        if (hasFull)
            values.Add(((byte)ModeFullSpeed, "Full"));

        var explained = new HashSet<long>([.. autos, .. levels, ModeFullSpeed]);
        var unexplained = use.Written.Count(value => !explained.Contains(value));
        var score = 3 + (hasFull ? 2 : 0) + Math.Min(levels.Length, 3) + (use.Compared.Count > 0 ? 1 : 0) - unexplained;
        // A common on/off flag (0 and 0xFF) is not evidence for eight fan speeds.
        if (autos.Length != 1 || auto != ModeAutoBit || !levels.Contains(0) || !levels.Contains(7) || unexplained != 0)
            return new ControlCandidate(use.Field, "mode byte", null, score,
                $"{Uses(use)}. The speed range or automatic mode is ambiguous, so this setting can't be tested.");

        return new ControlCandidate(
            use.Field,
            "mode byte",
            new EcFanControl(use.Field.Register(), auto, hasFull ? (byte)ModeFullSpeed : null, Evenly([.. values])),
            score,
            $"{Uses(use)}: a mode byte, where 0x{auto:X2} hands the fan back, 0–7 are levels" +
            (hasFull ? " and 0x40 is full speed." : "."));
    }

    /// <summary>
    /// A percentage byte: the firmware writes 100 and other values up to 100. It can be tested only when the firmware also
    /// writes a value above 100, the likeliest to hand the fan back.
    /// </summary>
    private static ControlCandidate? PercentByte(EcFieldConstants use)
    {
        var duties = use.Written.Where(value => value is >= 0 and <= 100).ToArray();
        if (!duties.Contains(100) || duties.Length < 2)
            return null;

        var others = use.Written.Where(value => value > 100).ToArray();
        if (others.Length > 1)
            return null;

        // Only try percentages that the firmware actually writes, including an intermediate speed.
        var values = duties.Order().Select(value => new EcLevel($"{value} %", (byte)value, value)).ToArray();
        var control = others is [<= byte.MaxValue] && duties.Contains(0) && duties.Length >= 3
            ? new EcFanControl(use.Field.Register(), (byte)others[0], 100, values) : null;
        var handBack = control is null
            ? "; the speeds or automatic setting are unclear, so it can't be tested"
            : $"; 0x{others[0]:X2} likely hands it back";
        return new ControlCandidate(use.Field, "percentage byte", control, 2 + (control is null ? 0 : 1), $"{Uses(use)}: a percentage{handBack}.");
    }

    /// <summary>A PWM byte from 0 to 255: the firmware writes 0xFF and a value above 100. No value is left to hand it back.</summary>
    private static ControlCandidate? PwmByte(EcFieldConstants use)
    {
        if (!use.Written.Contains(0xFF) || !use.Written.Any(value => value is > 100 and < 0xFF))
            return null;

        return new ControlCandidate(
            use.Field,
            "PWM byte",
            null,
            1,
            $"{Uses(use)}: a duty from 0 to 255, which leaves no value that hands the fan back, so it can't be tested.");
    }

    /// <summary>Spreads the levels' percentages evenly until a test measures them.</summary>
    private static EcLevel[] Evenly((byte Value, string Label)[] values) =>
        values.Select((entry, index) => new EcLevel(entry.Label, entry.Value, index * 100f / (values.Length - 1))).ToArray();

    private static string Uses(EcFieldConstants use)
    {
        var text = $"The firmware's code writes {List(use.Written)} to {use.Field.Name} (0x{use.Field.Offset:X2})";
        return use.Compared.Count > 0 ? $"{text} and compares it with {List(use.Compared)}" : text;
    }

    private static string List(IEnumerable<long> values) => string.Join(", ", values.Order().Select(value => $"0x{value:X2}"));

    private static byte Register(this EcField field) => (byte)field.Offset;
}
