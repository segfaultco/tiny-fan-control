using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TinyFanControl.Perf;

/// <summary>What a process costs while it runs: CPU cycles, and wakeups.</summary>
/// <remarks>
/// A wakeup is a context switch: a thread waking to run, which is what keeps a CPU out of its deep sleep states. Windows
/// counts them per thread, so a thread that exits between two snapshots takes its count along.
/// </remarks>
internal static partial class ProcessActivity
{
    private const int SystemProcessInformation = 5;
    private const uint InfoLengthMismatch = 0xC0000004;

    // SYSTEM_PROCESS_INFORMATION and SYSTEM_THREAD_INFORMATION, as laid out in a 64-bit process.
    private const int ProcessIdOffset = 0x50;
    private const int ProcessSize = 0x100;
    private const int ThreadSize = 0x50;
    private const int ThreadIdOffset = 0x30; // ClientId.UniqueThread
    private const int ContextSwitchesOffset = 0x40;

    /// <summary>Gets the CPU cycles the process's threads have used, the exited ones included.</summary>
    public static ulong Cycles(Process process) =>
        QueryProcessCycleTime(process.SafeHandle, out var cycles) ? cycles : throw new Win32Exception();

    /// <summary>Gets the context switches of each thread of the process, by thread id.</summary>
    public static Dictionary<long, long> Wakeups(Process process)
    {
        if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException("Wakeups are only read in a 64-bit process.");

        var size = 1 << 20;
        while (true)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out var needed);
                if (status == InfoLengthMismatch)
                {
                    size = Math.Max(size * 2, needed + (64 << 10));
                    continue;
                }

                if (status != 0) throw new Win32Exception(RtlNtStatusToDosError(status));
                return ThreadsOf(buffer, process.Id);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    /// <summary>The context switches between two snapshots. A thread first seen in the second started in between.</summary>
    public static long Between(Dictionary<long, long> before, Dictionary<long, long> after) =>
        after.Sum(thread => thread.Value - before.GetValueOrDefault(thread.Key));

    private static Dictionary<long, long> ThreadsOf(nint buffer, int processId)
    {
        var entry = buffer;
        while (true)
        {
            var threads = Marshal.ReadInt32(entry, 4);
            if (Marshal.ReadInt64(entry, ProcessIdOffset) == processId)
            {
                var switches = new Dictionary<long, long>(threads);
                for (var i = 0; i < threads; i++)
                {
                    var thread = entry + ProcessSize + i * ThreadSize;
                    switches[Marshal.ReadInt64(thread, ThreadIdOffset)] = (uint)Marshal.ReadInt32(thread, ContextSwitchesOffset);
                }

                return switches;
            }

            var next = Marshal.ReadInt32(entry);
            if (next == 0) throw new InvalidOperationException($"Process {processId} is not running.");
            entry += next;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryProcessCycleTime(SafeProcessHandle process, out ulong cycles);

    [LibraryImport("ntdll.dll")]
    private static partial uint NtQuerySystemInformation(int informationClass, nint information, int length, out int returnLength);

    [LibraryImport("ntdll.dll")]
    private static partial int RtlNtStatusToDosError(uint status);
}
