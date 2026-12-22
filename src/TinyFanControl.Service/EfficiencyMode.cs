using System.Runtime.InteropServices;

namespace TinyFanControl.Service;

/// <summary>
/// Windows' efficiency mode (EcoQoS): the processor runs the service at its most efficient clock, on efficient cores where
/// it has them. Nobody waits for a tick, and one takes milliseconds.
/// </summary>
internal static partial class EfficiencyMode
{
    private const int ProcessPowerThrottling = 4;
    private const uint ExecutionSpeed = 0x1;

    /// <summary>Asks for it. Where Windows doesn't have it, nothing changes.</summary>
    public static void Enter()
    {
        var state = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed, StateMask = ExecutionSpeed };
        SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, in state, Marshal.SizeOf<PowerThrottlingState>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(nint process, int informationClass, in PowerThrottlingState information, int size);
}
