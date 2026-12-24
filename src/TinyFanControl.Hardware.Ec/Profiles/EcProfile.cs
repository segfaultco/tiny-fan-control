using TinyFanControl.Hardware.Ec.Transport;

namespace TinyFanControl.Hardware.Ec.Profiles;

/// <summary>
/// Where a machine's fan and temperatures sit in its embedded controller, and what to write there. Data only: the session
/// reads and writes nothing a profile doesn't name. Only a built-in profile validated for the machine, or the profile its
/// user made with discovery, is ever used (<see cref="EcPolicy"/>).
/// </summary>
/// <param name="Name">What the machine is called, e.g. "ThinkPad X1 Carbon Gen 8".</param>
/// <param name="Fan">The fan.</param>
/// <param name="Temperatures">The temperatures, which may read absent on a given machine.</param>
public sealed record EcProfile(string Name, EcFanProfile Fan, IReadOnlyList<EcTemperature> Temperatures)
{
    /// <summary>The same profile with <paramref name="control"/>, or with none, for a fan that is only monitored.</summary>
    public EcProfile WithControl(EcFanControl? control) => this with { Fan = Fan with { Control = control } };

    /// <summary>Tells what is wrong with the profile, or <see langword="null"/> when nothing is.</summary>
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Name))
            return "It has no name.";

        if (Fan is null)
            return "It has no fan.";

        if (Fan.Problem() is { } fanProblem)
            return fanProblem;

        if (Temperatures is null)
            return "It has no list of temperatures.";

        if (Temperatures.Any(temperature => temperature is null || string.IsNullOrWhiteSpace(temperature.Name)))
            return "A temperature has no name.";

        return Temperatures.Select(temperature => temperature.Register).Distinct().Count() == Temperatures.Count
            ? null
            : "Two temperatures read the same register.";
    }
}

/// <summary>A fan whose speed can be read, and maybe controlled.</summary>
/// <param name="Control">How to control it, or <see langword="null"/> for a fan that is only monitored.</param>
/// <param name="RpmRegister">The register the speed starts at.</param>
/// <param name="RpmWidth">The speed's bits: 8 or 16.</param>
/// <param name="RpmBigEndian">Whether a 16-bit speed has its high byte first.</param>
public sealed record EcFanProfile(EcFanControl? Control, byte RpmRegister, int RpmWidth, bool RpmBigEndian)
{
    /// <summary>How many registers one reading of the speed asks for.</summary>
    internal int SpeedReads => RpmWidth == 16 ? EcRegisters.WordReads : 1;

    /// <summary>Reads the fan's speed, or gives <see langword="null"/> when the controller doesn't answer.</summary>
    internal float? TryReadSpeed(IEmbeddedController controller) => RpmWidth == 16
        ? EcRegisters.TryReadWord(controller, RpmRegister, RpmBigEndian)
        : EcRegisters.TryRead(controller, RpmRegister);

    /// <summary>Reads the fan's speed and then independent registers, in one transaction when nothing interrupts.</summary>
    /// <param name="registers">Room for the speed's <see cref="SpeedReads"/>, then the independent registers.</param>
    /// <param name="values">As much room, then what the independent registers gave.</param>
    internal float? TryReadSpeedAndOthers(IEmbeddedController controller, Span<byte> registers, Span<byte?> values)
    {
        if (RpmWidth == 16)
            return EcRegisters.TryReadWordAndOthers(controller, RpmRegister, RpmBigEndian, registers, values);

        registers[0] = RpmRegister;
        EcRegisters.TryRead(controller, registers, values);
        return values[0];
    }

    public string? Problem()
    {
        if (Control?.Problem() is { } controlProblem)
            return controlProblem;

        if (RpmWidth is not (8 or 16))
            return "The speed must have 8 or 16 bits.";

        return RpmWidth == 16 && RpmRegister == byte.MaxValue ? "A 16-bit speed can't start at the last register." : null;
    }
}

/// <summary>A fan control: levels written to one register.</summary>
/// <param name="Register">The register a level, or the automatic value, is written to.</param>
/// <param name="AutoValue">What hands the fan back to the controller's own regulation.</param>
/// <param name="FullValue">What runs it as fast as it goes, if the controller has such a value.</param>
/// <param name="Levels">The levels, slowest first.</param>
public sealed record EcFanControl(byte Register, byte AutoValue, byte? FullValue, IReadOnlyList<EcLevel> Levels)
{
    /// <summary>Gets every value the control may be written: the levels' and the automatic one.</summary>
    public IReadOnlySet<byte> AllowedValues => new HashSet<byte>([AutoValue, .. Levels.Select(level => level.Value)]);

    public string? Problem()
    {
        if (Levels is null || Levels.Count < 2)
            return "The fan needs at least two levels.";

        if (Levels.Any(level => level is null || string.IsNullOrWhiteSpace(level.Label)))
            return "A level has no label.";

        for (var index = 0; index < Levels.Count; index++)
        {
            var percent = Levels[index].Percent;
            if (!float.IsFinite(percent) || percent is < 0f or > 100f)
                return "A level's percentage is outside 0–100 %.";

            if (index > 0 && percent <= Levels[index - 1].Percent)
                return "The levels' percentages don't rise.";
        }

        var values = Levels.Select(level => level.Value).ToArray();
        if (values.Distinct().Count() != values.Length || values.Contains(AutoValue))
            return "Two levels, or a level and the automatic value, write the same value.";

        return FullValue is { } full && !values.Contains(full) ? "The full-speed value isn't one of the levels." : null;
    }
}

/// <param name="Label">What the level is called, e.g. "3".</param>
/// <param name="Value">What is written to the control register for it.</param>
/// <param name="Percent">Roughly how fast the fan runs at it, in percent of full speed.</param>
public sealed record EcLevel(string Label, byte Value, float Percent);

/// <param name="Register">The register that holds the temperature, in °C.</param>
/// <param name="Name">What the firmware calls it, e.g. "TMP0".</param>
public sealed record EcTemperature(byte Register, string Name);
