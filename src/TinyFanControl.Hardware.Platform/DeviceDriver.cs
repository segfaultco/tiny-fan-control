using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace TinyFanControl.Hardware.Platform;

/// <summary>A kernel driver's device, opened to read and write, that takes requests through <c>DeviceIoControl</c>.</summary>
public sealed class DeviceDriver : IDisposable
{
    private readonly SafeFileHandle handle;

    private DeviceDriver(SafeFileHandle handle) => this.handle = handle;

    /// <summary>Opens the device at <paramref name="path"/>, or gives <see langword="null"/> when its driver isn't installed or this process may not open it.</summary>
    public static DeviceDriver? TryOpen(string path)
    {
        var handle = PInvoke.CreateFile(
            path,
            (uint)(GENERIC_ACCESS_RIGHTS.GENERIC_READ | GENERIC_ACCESS_RIGHTS.GENERIC_WRITE),
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            0,
            null);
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
        if (!PInvoke.DeviceIoControl(handle, code, input, output, out var returned, null))
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        return (int)returned;
    }

    public void Dispose() => handle.Dispose();
}
