using System.Buffers.Binary;
using Windows.Win32;
using Windows.Win32.System.SystemInformation;

namespace TinyFanControl.Hardware.Platform;

/// <summary>
/// The machine's ACPI tables, as its firmware gave them to Windows. Reading them needs no driver and no elevation.
/// </summary>
public static class AcpiTables
{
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
        var size = PInvoke.GetSystemFirmwareTable(FIRMWARE_TABLE_PROVIDER.ACPI, id, Span<byte>.Empty);
        if (size == 0)
            return null;

        var table = new byte[size];
        return PInvoke.GetSystemFirmwareTable(FIRMWARE_TABLE_PROVIDER.ACPI, id, table) == size ? table : null;
    }
}
