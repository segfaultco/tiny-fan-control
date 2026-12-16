using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace TinyFanControl.Hardware.Platform;

/// <summary>
/// The machine's ACPI tables, as its firmware gave them to Windows. Reading them needs no driver and no elevation.
/// </summary>
public static class AcpiTables
{
    private const uint AcpiProvider = 0x41435049; // 'ACPI'

    /// <summary>
    /// Gets the DSDT, the table that describes the machine's devices, the embedded controller's registers among them, or
    /// <see langword="null"/> when Windows doesn't give it.
    /// </summary>
    public static byte[]? ReadDsdt() => Read("DSDT");

    /// <summary>Gets the first table with <paramref name="signature"/>, or <see langword="null"/> when there is none.</summary>
    /// <param name="signature">Four ASCII characters, e.g. <c>DSDT</c>.</param>
    public static byte[]? Read(string signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        if (!OperatingSystem.IsWindows() || signature.Length != 4)
            return null;

        Span<byte> name = stackalloc byte[4];
        for (var index = 0; index < 4; index++)
            name[index] = (byte)signature[index];

        var id = BinaryPrimitives.ReadUInt32LittleEndian(name);
        var size = GetSystemFirmwareTable(AcpiProvider, id, null, 0);
        if (size == 0)
            return null;

        var table = new byte[size];
        return GetSystemFirmwareTable(AcpiProvider, id, table, size) == size ? table : null;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint id, byte[]? buffer, uint size);
}
