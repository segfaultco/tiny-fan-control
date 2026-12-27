using TinyFanControl.Hardware.Dell;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Tests.Dell;

/// <summary>An XPS 15 9500 that behaves as a real one did; see <c>.issue/hw/dell.md</c>. Its lists were recorded on it.</summary>
internal sealed class FakeDell : IDellFirmware
{
    private const string TemperatureList =
        "3800000000388155005229813300442C814600082D814B005524812800441F812300082A813C00442B814300442E813700082E815000111E814600FF";

    public static MachineIdentity Machine { get; } = new("Dell Inc.", "XPS 15 9500", "05XYW7", "1.40.0");

    /// <summary>Gets or sets the list of its fans, in hexadecimal digits.</summary>
    public string FanList { get; set; } = "07000000000000020000FF";

    /// <summary>Gets or sets what every fan reads, in RPM.</summary>
    public uint? FanSpeed { get; set; } = 2800;

    /// <summary>Gets or sets what every sensor reads.</summary>
    public uint? Temperature { get; set; } = 57;

    /// <summary>Gets the level each fan was set to, while the firmware isn't running them.</summary>
    public uint[] Levels { get; } = [0, 0];

    public bool FirmwareRunsFans { get; private set; } = true;

    public ThermalModes? Modes { get; set; } = new(Supported: 0xF, Current: 1, AcousticMode: 0);

    /// <summary>Gets or sets whether the firmware refuses to give its fans up.</summary>
    public bool KeepsFans { get; set; }

    public int Reads { get; private set; }

    public int Writes { get; private set; }

    public byte[] ReadList(uint method)
    {
        Reads++;

        // The firmware fills only the start of the buffer it is given.
        var list = new byte[512];
        Convert.FromHexString(method == 0x20 ? FanList : TemperatureList).CopyTo(list, 0);
        return list;
    }

    public uint? Run(uint command, uint argument)
    {
        switch (command)
        {
            case 0x02A3:
                Reads++;
                return FanSpeed;

            case 0x10A3:
                Reads++;
                return Temperature;

            case 0x34A3:
                Writes++;
                FirmwareRunsFans = KeepsFans;
                return KeepsFans ? null : 0;

            case 0x35A3:
                Writes++;
                FirmwareRunsFans = true;
                return 0;

            case 0x01A3:
                Writes++;
                var (fan, level) = (argument & 0xFF, argument >> 8);
                if (level > 2)
                    return null;

                Levels[fan] = level;
                return 0;

            default:
                throw new ArgumentOutOfRangeException(nameof(command), $"Unexpected command 0x{command:X4}.");
        }
    }

    public ThermalModes? RunThermal(uint operation, uint argument)
    {
        if (operation == 0)
        {
            Reads++;
            return Modes;
        }

        Writes++;
        return Modes = Modes is { } current ? current with { Current = argument & 0xFF, AcousticMode = argument >> 8 } : null;
    }

    public void Dispose()
    {
    }
}
