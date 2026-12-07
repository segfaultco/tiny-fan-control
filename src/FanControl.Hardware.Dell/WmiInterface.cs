using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FanControl.Hardware.Dell;

/// <summary>
/// One of the firmware's WMI interfaces, called by its GUID. The usual way, through a WMI class, doesn't work: Dell's
/// firmware describes no class for its fan commands.
/// </summary>
internal sealed class WmiInterface : SafeHandleZeroOrMinusOneIsInvalid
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
    public byte[] Execute(string instance, uint method, byte[] input, int outputSize)
    {
        var output = new byte[outputSize];
        var size = (uint)outputSize;
        var error = WmiExecuteMethod(this, instance, method, (uint)input.Length, input, ref size, output);
        return error == 0 ? output : throw new Win32Exception((int)error);
    }

    protected override bool ReleaseHandle() => WmiCloseBlock(handle) == 0;

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint WmiOpenBlock(ref Guid id, uint access, out WmiInterface opened);

    [DllImport("advapi32.dll", EntryPoint = "WmiExecuteMethodW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint WmiExecuteMethod(WmiInterface target, string instance, uint method, uint inputSize, byte[] input, ref uint outputSize, byte[] output);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint WmiCloseBlock(nint opened);
}
