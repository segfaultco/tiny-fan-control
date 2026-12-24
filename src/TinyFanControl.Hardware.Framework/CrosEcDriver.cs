using System.Buffers.Binary;
using System.ComponentModel;
using TinyFanControl.Hardware.Framework.Native;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Framework;

/// <summary>
/// The controller through the CrosEC driver for Windows that Framework distributes, the one its <c>framework_tool</c>
/// uses. The driver frames the packets and keeps one caller at a time on the bus.
/// </summary>
/// <remarks>
/// The layouts follow framework-system's <c>chromium_ec/windows.rs</c> (BSD-3-Clause), the only published client of
/// the driver.
/// </remarks>
internal sealed class CrosEcDriver : ICrosEc
{
    private const string DevicePath = @"\\.\GLOBALROOT\Device\CrosEC";

    /// <summary>CTL_CODE(0x80EC, 0x801, METHOD_BUFFERED, FILE_READ_DATA | FILE_WRITE_DATA).</summary>
    private const uint CommandCode = 0x80ECE004;

    /// <summary>CTL_CODE(0x80EC, 0x802, METHOD_BUFFERED, FILE_READ_DATA).</summary>
    private const uint ReadMemoryCode = 0x80EC6008;

    /// <summary>Version, command, request size, response size and result, a 32-bit word each, before the data.</summary>
    private const int CommandHeaderSize = 5 * sizeof(uint);

    /// <summary>A host packet holds 256 bytes, of which its own header takes 8.</summary>
    internal const int MaxData = CrosEcNative.EC_LPC_HOST_PACKET_SIZE - 8;

    /// <summary>Offset and length, a 32-bit word each, before the bytes.</summary>
    private const int ReadMemoryHeaderSize = 2 * sizeof(uint);

    internal const int MemoryMapSize = CrosEcNative.EC_MEMMAP_SIZE;

    private const uint NoResult = 0xFF;

    private readonly DeviceDriver driver;

    /// <summary>What <see cref="ReadMemory"/> and <see cref="Run"/> send and receive: reused buffers, as the session runs one call at a time.</summary>
    private readonly byte[] memoryBuffer = new byte[ReadMemoryHeaderSize + MemoryMapSize];
    private readonly byte[] commandBuffer = new byte[CommandHeaderSize + MaxData];

    private CrosEcDriver(DeviceDriver driver) => this.driver = driver;

    /// <summary>
    /// Gets the controller, or <see langword="null"/> when the driver isn't installed, this process may not open it, or
    /// what answers has no ChromeOS EC memory map. Reads two bytes to tell, and writes nothing.
    /// </summary>
    public static CrosEcDriver? TryOpen()
    {
        if (DeviceDriver.TryOpen(DevicePath) is not { } device)
            return null;

        var driver = new CrosEcDriver(device);
        try
        {
            if (CrosEcMemoryMap.HasSignature(driver.ReadMemory(CrosEcMemoryMap.Id, 2)))
                return driver;
        }
        catch (Win32Exception)
        {
        }

        driver.Dispose();
        return null;
    }

    public byte[] ReadMemory(int offset, int length)
    {
        var result = new byte[length];
        ReadMemory(offset, result);
        return result;
    }

    public void ReadMemory(int offset, Span<byte> destination)
    {
        var length = destination.Length;
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + length, MemoryMapSize, nameof(destination));

        var buffer = memoryBuffer;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, (uint)offset);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), (uint)length);
        driver.Send(ReadMemoryCode, buffer, buffer);
        buffer.AsSpan(ReadMemoryHeaderSize, length).CopyTo(destination);
    }

    public byte[]? Run(ushort command, byte version, ReadOnlySpan<byte> request)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(request.Length, MaxData, nameof(request));

        var buffer = commandBuffer;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, version);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), command);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8), (uint)request.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12), MaxData);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16), NoResult);
        request.CopyTo(buffer.AsSpan(CommandHeaderSize));

        var returned = driver.Send(CommandCode, buffer, buffer);
        if (BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(16)) != 0)
            return null;

        var length = Math.Clamp(returned - CommandHeaderSize, 0, MaxData);
        return length == 0 ? [] : buffer.AsSpan(CommandHeaderSize, length).ToArray();
    }

    public void Dispose() => driver.Dispose();
}
