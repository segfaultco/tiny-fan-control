using System.Buffers.Binary;
using FanControl.Hardware.Handhelds;
using FanControl.Hardware.Handhelds.Asus;

namespace FanControl.Hardware.Tests.Handhelds;

/// <summary>A ROG Ally that behaves as <c>.issue/hw/handhelds.md</c> says its firmware does.</summary>
internal sealed class FakeAlly : IAllyFirmware
{
    public const uint CpuFanCurve = 0x00110024;
    public const uint GpuFanCurve = 0x00110025;

    public static MachineIdentity Machine { get; } = new("ASUSTeK COMPUTER INC.", "ROG Ally RC71L_RC71L", "RC71L", "RC71L.342");

    public uint Mode { get; set; }

    /// <summary>Gets or sets what both fans read, in hundreds of RPM.</summary>
    public int? FanSpeed { get; set; } = 35;

    public int? CpuTemperature { get; set; } = 55;

    /// <summary>Gets the curve each fan runs instead of its firmware's own, by the device it was written to.</summary>
    public Dictionary<uint, byte[]> Curves { get; } = [];

    public List<uint> SelectedModes { get; } = [];

    public int Reads { get; private set; }

    public int Writes { get; private set; }

    public int? Read(uint deviceId)
    {
        Reads++;
        return deviceId switch
        {
            0x00110013 or 0x00110014 => FanSpeed,
            0x00120094 => CpuTemperature,
            _ => throw new ArgumentOutOfRangeException(nameof(deviceId), $"Unexpected device 0x{deviceId:X8}."),
        };
    }

    public void Write(uint deviceId, ReadOnlySpan<byte> payload)
    {
        Writes++;
        switch (deviceId)
        {
            case 0x00120075:
                SelectMode(BinaryPrimitives.ReadUInt32LittleEndian(payload));
                break;

            case CpuFanCurve or GpuFanCurve:
                Curves[deviceId] = payload.ToArray();
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(deviceId), $"Unexpected device 0x{deviceId:X8}.");
        }
    }

    public void Dispose()
    {
    }

    /// <summary>Any mode, even the one it is in, drops both fans' curves.</summary>
    private void SelectMode(uint mode)
    {
        if (mode > 2)
            throw new ArgumentOutOfRangeException(nameof(mode), $"Mode {mode} must never be written.");

        Mode = mode;
        SelectedModes.Add(mode);
        Curves.Clear();
    }
}
