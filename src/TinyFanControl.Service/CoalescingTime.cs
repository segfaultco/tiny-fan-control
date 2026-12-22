using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TinyFanControl.Service;

/// <summary>
/// The system's time with timers that may fire a little late, so that Windows fires them together with others instead of
/// waking an idle processor for each. .NET's own timers don't allow Windows any delay.
/// </summary>
internal sealed partial class CoalescingTime : TimeProvider
{
    /// <summary>How late a timer may fire, as a fraction of its period.</summary>
    public const double Window = 0.04;

    public static CoalescingTime Instance { get; } = new();

    private CoalescingTime()
    {
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var timer = new CoalescingTimer(callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>A timer of Windows' own thread pool, which the service uses anyway.</summary>
    private sealed unsafe partial class CoalescingTimer : ITimer
    {
        /// <summary>
        /// The timers that aren't disposed, by the id their callback gets. A callback that Windows had queued already may
        /// come after the disposal: it finds nothing here.
        /// </summary>
        private static readonly ConcurrentDictionary<nint, CoalescingTimer> Timers = new();

        private static long lastId;

        private readonly TimerCallback callback;
        private readonly object? state;
        private readonly nint id;
        private readonly nint handle;
        private readonly Lock gate = new();
        private bool disposed;

        public CoalescingTimer(TimerCallback callback, object? state)
        {
            this.callback = callback;
            this.state = state;
            id = (nint)Interlocked.Increment(ref lastId);
            handle = CreateThreadpoolTimer(&Fire, id, 0);
            if (handle == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            Timers[id] = this;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (gate)
            {
                if (disposed)
                    return false;

                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    SetThreadpoolTimer(handle, null, 0, 0);
                    return true;
                }

                var due = -dueTime.Ticks; // negative: from now, in the 100 ns that a TimeSpan counts in too
                var periodMs = period == Timeout.InfiniteTimeSpan ? 0 : (uint)period.TotalMilliseconds;
                var window = (uint)((periodMs == 0 ? dueTime.TotalMilliseconds : periodMs) * Window);
                SetThreadpoolTimer(handle, &due, periodMs, window);
                return true;
            }
        }

        /// <remarks>Doesn't wait for a callback that runs, which may be the caller.</remarks>
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                    return;

                disposed = true;
                Timers.TryRemove(id, out _);
                SetThreadpoolTimer(handle, null, 0, 0);
                CloseThreadpoolTimer(handle);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static void Fire(nint instance, nint id, nint timer)
        {
            if (Timers.TryGetValue(id, out var fired))
                fired.callback(fired.state);
        }

        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial nint CreateThreadpoolTimer(delegate* unmanaged[Stdcall]<nint, nint, nint, void> callback, nint context, nint environment);

        [LibraryImport("kernel32.dll")]
        private static partial void SetThreadpoolTimer(nint timer, long* dueTime, uint period, uint window);

        [LibraryImport("kernel32.dll")]
        private static partial void CloseThreadpoolTimer(nint timer);
    }
}
