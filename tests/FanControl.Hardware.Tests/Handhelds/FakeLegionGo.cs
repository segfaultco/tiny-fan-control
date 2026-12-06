using System.Buffers.Binary;
using FanControl.Hardware.Handhelds;
using FanControl.Hardware.Handhelds.Lenovo;

namespace FanControl.Hardware.Tests.Handhelds;

/// <summary>A Legion Go that behaves as <c>.issue/hw/handhelds.md</c> says its firmware does.</summary>
internal sealed class FakeLegionGo : ILegionGoFirmware
{
    public static MachineIdentity Machine { get; } = new("LENOVO", "83E1", "LNVNB161216", "N3CN39WW");

    private readonly byte[] speeds = new byte[10];

    public uint Mode { get; set; } = 2;

    public uint? FanRpm { get; set; } = 4000;

    public uint? CpuTemperature { get; set; } = 55;

    /// <summary>Gets whether the fan runs the uploaded table rather than its firmware's own.</summary>
    public bool RunsTable { get; private set; }

    public List<uint> SelectedModes { get; } = [];

    public int Reads { get; private set; }

    public int Writes { get; private set; }

    public uint? ReadFeature(uint id)
    {
        Reads++;
        return id switch
        {
            0x04030001 => FanRpm,
            0x05040000 => CpuTemperature,
            _ => throw new ArgumentOutOfRangeException(nameof(id), $"Unexpected feature 0x{id:X8}."),
        };
    }

    public uint? ReadMode()
    {
        Reads++;
        return Mode;
    }

    /// <summary>Quiet, Balanced and Performance drop the table; Custom keeps it.</summary>
    public void SelectMode(uint mode)
    {
        if (mode is not (1 or 2 or 3 or 0xFF))
            throw new ArgumentOutOfRangeException(nameof(mode), $"Mode 0x{mode:X} must never be written.");

        Writes++;
        SelectedModes.Add(mode);
        Mode = mode;
        if (mode != 0xFF)
            RunsTable = false;
    }

    public uint[] ReadFanTable() => speeds.Select(speed => (uint)speed).ToArray();

    /// <summary>Uses only the low byte of each speed, and ignores everything else in the table.</summary>
    public void WriteFanTable(byte[] table)
    {
        Writes++;
        for (var step = 0; step < speeds.Length; step++)
        {
            speeds[step] = (byte)BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(0x06 + (step * 2)));
        }

        RunsTable = true;
    }

    public void Dispose()
    {
    }
}
