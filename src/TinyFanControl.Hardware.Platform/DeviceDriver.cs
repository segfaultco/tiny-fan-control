using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TinyFanControl.Hardware.Platform;

/// <summary>A kernel driver's device, opened to read and write, that takes requests through <c>DeviceIoControl</c>.</summary>
public sealed partial class DeviceDriver : IDisposable
{
    private readonly SafeFileHandle handle;

    private DeviceDriver(SafeFileHandle handle) => this.handle = handle;

    /// <summary>Opens the device at <paramref name="path"/>, or gives <see langword="null"/> when its driver isn't installed or this process may not open it.</summary>
    public static DeviceDriver? TryOpen(string path)
    {
        const uint readWrite = 0xC0000000;
        const uint shareReadWrite = 3;
        const uint openExisting = 3;

        var handle = CreateFile(path, readWrite, shareReadWrite, 0, openExisting, 0, 0);
        if (!handle.IsInvalid)
            return new DeviceDriver(handle);

        handle.Dispose();
        return null;
    }

    /// <summary>Sends <paramref name="input"/> with the control code <paramref name="code"/> and receives the answer into <paramref name="output"/>, which may be the same buffer.</summary>
    /// <returns>How many bytes came back.</returns>
    /// <exception cref="Win32Exception">Thrown when the driver refuses the request.</exception>
    public unsafe int Send(uint code, ReadOnlySpan<byte> input, Span<byte> output)
    {
        fixed (byte* inPtr = input)
        fixed (byte* outPtr = output)
        {
            if (!DeviceIoControl(handle, code, inPtr, input.Length, outPtr, output.Length, out var returned, 0))
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            return returned;
        }
    }

    public void Dispose() => handle.Dispose();

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle handle, uint code, byte* input, int inputSize, byte* output, int outputSize, out int returned, nint overlapped);
}
