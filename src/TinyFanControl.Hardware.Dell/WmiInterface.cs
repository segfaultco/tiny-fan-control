using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TinyFanControl.Hardware.Dell;

/// <summary>
/// One of the firmware's WMI interfaces, called by its GUID. The usual way, through a WMI class, doesn't work: Dell's
/// firmware describes no class for its fan commands.
/// </summary>
internal sealed partial class WmiInterface : SafeHandleZeroOrMinusOneIsInvalid
{
    private const uint QueryAndExecute = 0x11;

    public WmiInterface()
        : base(ownsHandle: true)
    {
    }

    /// <summary>Gets the interface, or <see langword="null"/> when this machine has none or this process isn't elevated.</summary>
    public static WmiInterface? TryOpen(Guid id)
    {
        if (WmiOpenBlock(ref id, QueryAndExecute, out var opened) == 0)
            return opened;

        opened.Dispose();
        return null;
    }

    /// <exception cref="Win32Exception">Thrown when Windows can't run the method.</exception>
    public byte[] Execute(string instance, uint method, ReadOnlySpan<byte> input, int outputSize)
    {
        var output = new byte[outputSize];
        Execute(instance, method, input, output);
        return output;
    }

    /// <summary>Zero-allocation span overload for fixed-size WMI calls.</summary>
    /// <exception cref="Win32Exception">Thrown when Windows can't run the method.</exception>
    public unsafe void Execute(string instance, uint method, ReadOnlySpan<byte> input, Span<byte> output)
    {
        var size = (uint)output.Length;
        fixed (byte* inPtr = input)
        fixed (byte* outPtr = output)
        {
            var error = WmiExecuteMethod(this, instance, method, (uint)input.Length, inPtr, ref size, outPtr);
            if (error != 0)
                throw new Win32Exception((int)error);
        }
    }

    protected override bool ReleaseHandle() => WmiCloseBlock(handle) == 0;

    [LibraryImport("advapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WmiOpenBlock(ref Guid id, uint access, out WmiInterface opened);

    [LibraryImport("advapi32.dll", EntryPoint = "WmiExecuteMethodW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial uint WmiExecuteMethod(WmiInterface target, string instance, uint method, uint inputSize, byte* input, ref uint outputSize, byte* output);

    [LibraryImport("advapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WmiCloseBlock(nint opened);
}
