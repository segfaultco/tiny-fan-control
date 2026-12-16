using System.Numerics;
using System.Runtime.InteropServices;
using TinyFanControl.Core.Hardware;

namespace TinyFanControl.Hardware.Platform;

/// <summary>
/// Keeps every logical processor busy with vector multiply-adds, which draw more power than scalar math, so the CPU
/// warms up. The threads run at below-normal priority, so anything the user runs goes first, and they opt out of
/// Windows' efficiency mode, which would otherwise slow them down in a background service.
/// </summary>
/// <param name="workers">How many threads work at once: one per logical processor by default.</param>
public sealed class BusyThreadsLoad(int workers) : ICpuLoad
{
    public BusyThreadsLoad()
        : this(Environment.ProcessorCount)
    {
    }

    public IDisposable Start() => new Running(workers);

    /// <summary>The threads at work, until disposed.</summary>
    internal sealed class Running : IDisposable
    {
        /// <summary>How long disposing waits for the threads in all. A round of work takes well under a millisecond.</summary>
        private static readonly TimeSpan StopWithin = TimeSpan.FromSeconds(2);

        private readonly Thread[] threads;
        private readonly long[] rounds;
        private volatile bool stopping;

        public Running(int count)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
            rounds = new long[count];
            threads = new Thread[count];
            for (var index = 0; index < count; index++)
            {
                var worker = index;
                threads[index] = new Thread(() => Work(worker))
                {
                    IsBackground = true,
                    Priority = ThreadPriority.BelowNormal,
                    Name = "CPU load",
                };
            }

            try
            {
                foreach (var thread in threads)
                    thread.Start();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public int Workers => threads.Length;

        /// <summary>Whether every thread has ended.</summary>
        public bool IsStopped => threads.All(thread => !thread.IsAlive);

        /// <summary>How many rounds of work <paramref name="worker"/> finished: tests see each thread work.</summary>
        public long RoundsOf(int worker) => Volatile.Read(ref rounds[worker]);

        public void Dispose()
        {
            stopping = true;
            var deadline = DateTime.UtcNow + StopWithin;
            foreach (var thread in threads)
            {
                var left = deadline - DateTime.UtcNow;
                if (thread.IsAlive && left > TimeSpan.Zero)
                    thread.Join(left);
            }
        }

        private void Work(int worker)
        {
            KeepFullSpeed();

            // Eight independent chains keep both multiply-add units busy; x = x * 0.999999 + 1e-6 stays at 1.
            var scale = new Vector<double>(0.999999);
            var offset = new Vector<double>(1e-6);
            Vector<double> a = Vector<double>.One, b = a, c = a, d = a, e = a, f = a, g = a, h = a;
            while (!stopping)
            {
                for (var step = 0; step < 10_000; step++)
                {
                    a = Vector.FusedMultiplyAdd(a, scale, offset);
                    b = Vector.FusedMultiplyAdd(b, scale, offset);
                    c = Vector.FusedMultiplyAdd(c, scale, offset);
                    d = Vector.FusedMultiplyAdd(d, scale, offset);
                    e = Vector.FusedMultiplyAdd(e, scale, offset);
                    f = Vector.FusedMultiplyAdd(f, scale, offset);
                    g = Vector.FusedMultiplyAdd(g, scale, offset);
                    h = Vector.FusedMultiplyAdd(h, scale, offset);
                }

                Volatile.Write(ref rounds[worker], rounds[worker] + 1);
            }

            GC.KeepAlive(a + b + c + d + e + f + g + h);
        }

        /// <summary>Asks Windows not to run this thread in efficiency mode (EcoQoS). Without it, nothing changes.</summary>
        private static void KeepFullSpeed()
        {
            if (!OperatingSystem.IsWindows())
                return;

            var state = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed, StateMask = 0 };
            SetThreadInformation(GetCurrentThread(), ThreadPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>());
        }

        private const int ThreadPowerThrottling = 3;
        private const uint ExecutionSpeed = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetThreadInformation(IntPtr thread, int informationClass, ref PowerThrottlingState information, int size);
    }
}
