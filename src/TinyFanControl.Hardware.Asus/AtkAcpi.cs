using System.Buffers.Binary;
using System.ComponentModel;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Asus;

/// <summary>A ROG Ally's firmware through the ASUS System Control Interface driver.</summary>
internal sealed class AtkAcpi : IAllyFirmware
{
    /// <summary>"DSTS" and "DEVS", the firmware's names for reading and writing.</summary>
    internal const uint ReadMethod = 0x53545344;
    internal const uint WriteMethod = 0x53564544;

    private const string DevicePath = @"\\.\ATKACPI";
    private const uint ControlCode = 0x0022240C;
    private const int ResponseSize = 16;

    /// <summary>Added to every value read from a device the firmware has; one it doesn't have reads as less.</summary>
    private const int PresenceOffset = 0x10000;

    private const uint Accepted = 1;

    private readonly DeviceDriver driver;

    private AtkAcpi(DeviceDriver driver) => this.driver = driver;

    /// <summary>Gets the firmware, or <see langword="null"/> when the driver isn't installed.</summary>
    public static AtkAcpi? TryOpen() => DeviceDriver.TryOpen(DevicePath) is { } driver ? new AtkAcpi(driver) : null;

    public int? Read(uint deviceId)
    {
        try
        {
            Span<byte> request = stackalloc byte[4 * sizeof(uint)];
            WriteRequest(request, ReadMethod, deviceId, stackalloc byte[sizeof(uint)]);
            return Decode(Send(request));
        }
        catch (Win32Exception)
        {
            // A reading that fails is missing, so the rest of the tick goes on.
            return null;
        }
    }

    public void Write(uint deviceId, ReadOnlySpan<byte> payload)
    {
        var total = (3 * sizeof(uint)) + payload.Length;
        Span<byte> request = total <= 128 ? stackalloc byte[total] : new byte[total];
        WriteRequest(request, WriteMethod, deviceId, payload);
        if (Send(request) != Accepted)
            throw new InvalidOperationException($"The firmware refused a write to device 0x{deviceId:X8}.");
    }

    public void Dispose() => driver.Dispose();

    /// <summary>Lays a call out as the driver takes it: the method, the length of what follows, the device id, the payload.</summary>
    internal static byte[] Request(uint method, uint deviceId, ReadOnlySpan<byte> payload)
    {
        var request = new byte[(3 * sizeof(uint)) + payload.Length];
        WriteRequest(request, method, deviceId, payload);
        return request;
    }

    private static void WriteRequest(Span<byte> destination, uint method, uint deviceId, ReadOnlySpan<byte> payload)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(destination, method);
        BinaryPrimitives.WriteInt32LittleEndian(destination[4..], sizeof(uint) + payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[8..], deviceId);
        payload.CopyTo(destination[12..]);
    }

    /// <summary>Gets the value in a read's response, or <see langword="null"/> when the firmware doesn't have the device.</summary>
    internal static int? Decode(uint response) => unchecked((int)response) - PresenceOffset is >= 0 and var value ? value & 0xFFFF : null;

    private uint Send(ReadOnlySpan<byte> request)
    {
        Span<byte> response = stackalloc byte[ResponseSize];
        driver.Send(ControlCode, request, response);

        return BinaryPrimitives.ReadUInt32LittleEndian(response);
    }
}
