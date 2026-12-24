using System.Buffers.Binary;
using System.Text;
using TinyFanControl.Hardware.Framework;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Tests.Framework;

/// <summary>
/// A ChromeOS embedded controller as <c>ec_commands.h</c> lays it out, with a Framework Laptop's sensors. Nothing in it
/// was recorded on a Framework: the names and readings are plausible, not measured.
/// </summary>
internal sealed class FakeFramework : ICrosEc
{
    private readonly byte[] map = new byte[0xFF];
    private readonly (string Name, byte Type)?[] sensors = new (string Name, byte Type)?[24];

    public FakeFramework(int fans = 1)
    {
        map.AsSpan(0, 0x18 + 8).Fill(0xFF);
        map[0x20] = (byte)'E';
        map[0x21] = (byte)'C';
        map[0x23] = 2;
        Auto = Enumerable.Repeat(true, 4).ToArray();
        Duty = new int?[4];

        AddSensor(0, "F75303_Local", type: 1, celsius: 38);
        AddSensor(1, "F75303_CPU", type: 0, celsius: 52);
        AddSensor(2, "F75303_DDR", type: 1, celsius: 41);
        AddSensor(4, "APU", type: 0, celsius: 55);
        for (var fan = 0; fan < fans; fan++)
            SetFanSpeed(fan, 2400);
    }

    public static MachineIdentity Machine { get; } = new("Framework", "Laptop 13 (AMD Ryzen 7040Series)", "FRANMDCP07", "03.05");

    /// <summary>Gets or sets the versions of the duty command it takes, a bit each.</summary>
    public uint DutyVersions { get; set; } = 0b11;

    /// <summary>Gets or sets the versions of the automatic control command it takes, a bit each.</summary>
    public uint AutoVersions { get; set; } = 0b11;

    /// <summary>Gets whether each fan is under the controller's own thermal control.</summary>
    public bool[] Auto { get; }

    /// <summary>Gets the duty each fan was last given, in percent.</summary>
    public int?[] Duty { get; }

    /// <summary>Gets every command it was sent: the command, its version and its request.</summary>
    public List<(ushort Command, byte Version, byte[] Request)> Commands { get; } = [];

    public int Reads { get; private set; }

    public int Writes { get; private set; }

    /// <summary>Gets how many times it was disposed. It still answers after: every session over it disposes it.</summary>
    public int Disposals { get; private set; }

    public void AddSensor(int index, string name, byte type, int celsius)
    {
        sensors[index] = (name, type);
        SetTemperature(index, celsius);
    }

    /// <summary>Stores a temperature as the controller does: in kelvin, less 200.</summary>
    public void SetTemperature(int index, int celsius) => SetTemperatureByte(index, (byte)(celsius + 73));

    public void SetTemperatureByte(int index, byte stored) => map[index < 16 ? index : 0x18 + index - 16] = stored;

    public void SetFanSpeed(int fan, ushort rpm) => BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(0x10 + (2 * fan)), rpm);

    public void SetMemory(int offset, byte value) => map[offset] = value;

    public void ReadMemory(int offset, Span<byte> destination)
    {
        Reads++;
        map.AsSpan(offset, destination.Length).CopyTo(destination);
    }

    public byte[]? Run(ushort command, byte version, ReadOnlySpan<byte> request)
    {
        Commands.Add((command, version, request.ToArray()));
        switch (command)
        {
            case CrosEcCommands.GetCommandVersions:
                Reads++;
                return request[0] switch
                {
                    (byte)CrosEcCommands.SetFanDuty => LittleEndian(DutyVersions),
                    (byte)CrosEcCommands.AutomaticFanControl => LittleEndian(AutoVersions),
                    _ => null,
                };

            case CrosEcCommands.TemperatureSensorInfo:
                Reads++;
                if (sensors[request[0]] is not { } sensor)
                    return null;

                var info = new byte[33];
                Encoding.ASCII.GetBytes(sensor.Name).CopyTo(info, 0);
                info[32] = sensor.Type;
                return info;

            case CrosEcCommands.SetFanDuty:
                Writes++;
                if ((DutyVersions & (1u << version)) == 0)
                    return null;

                var percent = (int)BinaryPrimitives.ReadUInt32LittleEndian(request);
                foreach (var fan in version == 1 ? [request[4]] : Enumerable.Range(0, 4))
                    (Duty[fan], Auto[fan]) = (percent, false);

                return [];

            case CrosEcCommands.AutomaticFanControl:
                Writes++;
                if ((AutoVersions & (1u << version)) == 0)
                    return null;

                foreach (var fan in version == 1 ? [request[0]] : Enumerable.Range(0, 4))
                    (Duty[fan], Auto[fan]) = (null, true);

                return [];

            default:
                return null;
        }
    }

    public void Dispose() => Disposals++;

    private static byte[] LittleEndian(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }
}
