using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FanControl.Hardware.Handhelds.Asus;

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

    private readonly SafeFileHandle driver;

    private AtkAcpi(SafeFileHandle driver) => this.driver = driver;

    /// <summary>Gets the firmware, or <see langword="null"/> when the driver isn't installed.</summary>
    public static AtkAcpi? TryOpen()
    {
        const uint readWrite = 0xC0000000;
        const uint shareReadWrite = 3;
        const uint openExisting = 3;

        var driver = CreateFile(DevicePath, readWrite, shareReadWrite, 0, openExisting, 0, 0);
        if (!driver.IsInvalid)
            return new AtkAcpi(driver);

        driver.Dispose();
        return null;
    }

    public int? Read(uint deviceId)
    {
        try
        {
            return Decode(Send(Request(ReadMethod, deviceId, stackalloc byte[sizeof(uint)])));
        }
        catch (Win32Exception)
        {
            // A reading that fails is missing, so the rest of the tick goes on.
            return null;
        }
    }

    public void Write(uint deviceId, ReadOnlySpan<byte> payload)
    {
        if (Send(Request(WriteMethod, deviceId, payload)) != Accepted)
            throw new InvalidOperationException($"The firmware refused a write to device 0x{deviceId:X8}.");
    }

    public void Dispose() => driver.Dispose();

    /// <summary>Lays a call out as the driver takes it: the method, the length of what follows, the device id, the payload.</summary>
    internal static byte[] Request(uint method, uint deviceId, ReadOnlySpan<byte> payload)
    {
        var request = new byte[(3 * sizeof(uint)) + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(request, method);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(4), sizeof(uint) + payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8), deviceId);
        payload.CopyTo(request.AsSpan(12));
        return request;
    }

    /// <summary>Gets the value in a read's response, or <see langword="null"/> when the firmware doesn't have the device.</summary>
    internal static int? Decode(uint response) => unchecked((int)response) - PresenceOffset is >= 0 and var value ? value & 0xFFFF : null;

    private uint Send(byte[] request)
    {
        var response = new byte[ResponseSize];
        if (!DeviceIoControl(driver, ControlCode, request, request.Length, response, response.Length, out _, 0))
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        return BinaryPrimitives.ReadUInt32LittleEndian(response);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle driver, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);
}
