using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec.Profiles;

/// <summary>
/// A ThinkPad: its firmware declares the fan mode in <c>HFSP</c> and the fan's speed in <c>HSPD</c>. Its own code writes
/// 0x80 to hand the fan back and 7 for the top level, and on newer models tests for 0x40, full speed.
/// Facts: <c>.issue/hw/thinkpad.md</c>.
/// </summary>
/// <param name="validations">Where it was verified. None yet: the X1 Carbon Gen 8 findings are unverified.</param>
internal sealed class ThinkPadProfile(IReadOnlyList<EcValidation> validations) : IBuiltInProfile
{
    private const byte ControlRegister = 0x2F;
    private const byte SpeedRegister = 0x84;
    private const byte Auto = 0x80;
    private const byte FullSpeed = 0x40;

    public const string ProfileId = "thinkpad";

    /// <summary>The profile as it ships: no model is validated, so it opens no embedded controller.</summary>
    public static ThinkPadProfile Unvalidated { get; } = new([]);

    public string Id => ProfileId;

    public int Version => 1;

    public IReadOnlyList<EcValidation> Validations { get; } = validations;

    public bool MayFit(MachineIdentity machine) =>
        machine.Manufacturer.Equals("LENOVO", StringComparison.OrdinalIgnoreCase) &&
        machine.SystemFamily.StartsWith("ThinkPad", StringComparison.OrdinalIgnoreCase);

    public (EcProfile Profile, string Evidence)? Match(MachineIdentity machine, EcFieldMap fields)
    {
        if (!MayFit(machine) ||
            !fields.Has("HFSP", ControlRegister, 8) ||
            !fields.Has("HSPD", SpeedRegister, 16))
        {
            return null;
        }

        // The percentages are placeholders, roughly even, until the fan's speed at each level is measured on a device.
        EcLevel[] levels =
        [
            new("0", 0, 0f),
            new("1", 1, 12f),
            new("2", 2, 24f),
            new("3", 3, 36f),
            new("4", 4, 48f),
            new("5", 5, 60f),
            new("6", 6, 72f),
            new("7", 7, 84f),
            new("Full", FullSpeed, 100f),
        ];

        var temperatures = Enumerable.Range(0, 8)
            .Select(index => fields[$"TMP{index}"])
            .OfType<EcField>()
            .Where(field => field is { Bit: 0, Width: 8 })
            .Select(field => new EcTemperature((byte)field.Offset, field.Name))
            .DistinctBy(temperature => temperature.Register)
            .ToArray();

        var profile = new EcProfile(
            machine.SystemFamily,
            new EcFanProfile(
                new EcFanControl(ControlRegister, Auto, FullSpeed, levels),
                SpeedRegister,
                RpmWidth: 16,
                RpmBigEndian: false),
            temperatures);

        var evidence = string.Join(", ", new[] { "HFSP", "HSPD" }.Concat(temperatures.Select(temperature => temperature.Name))
            .Select(name => fields[name]!)
            .Select(field => $"{field.Name} 0x{field.Offset:X2}/{field.Width}"));
        return (profile, $"ThinkPad firmware: {evidence}");
    }
}
