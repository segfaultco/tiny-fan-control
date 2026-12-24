using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Dispatching;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// What continues an <c>await</c> on the UI thread, and how that thread waits: WinUI's own
/// <see cref="DispatcherQueueSynchronizationContext"/>, but guarded, and without handling messages during a wait.
/// </summary>
/// <remarks>It gets the exceptions of an <c>async void</c>. It allocates no more than WinUI's.</remarks>
internal sealed partial class UiThreadContext : SynchronizationContext
{
    private const int WaitFailed = -1;

    // Scratch: how often the UI thread waited, and whether it waits as .NET does by itself
    public static int Waits;
    public static readonly bool Pumps = Environment.GetEnvironmentVariable("TFC_PUMP") == "1";

    private static readonly int Hold = int.TryParse(Environment.GetEnvironmentVariable("TFC_HOLD"), out var ms) ? ms : 0;

    /// <summary>Scratch: has the UI thread wait for a lock that another thread holds for a while.</summary>
    public static void WaitForHeldLock()
    {
        if (Hold == 0) return;
        var gate = new ReaderWriterLockSlim();
        var isHeld = false;
        new Thread(() =>
        {
            gate.EnterWriteLock();
            Volatile.Write(ref isHeld, true);
            Thread.Sleep(Hold);
            gate.ExitWriteLock();
        }) { IsBackground = true }.Start();
        while (!Volatile.Read(ref isHeld)) Thread.Sleep(0);
        gate.EnterReadLock();
        gate.ExitReadLock();
    }

    /// <summary>Scratch: keeps .NET's cache of WinRT objects busy from other threads, and says how often the UI thread waited.</summary>
    public static void Contend()
    {
        if (Environment.GetEnvironmentVariable("TFC_WAITS") is { Length: > 0 } path)
        {
            new Thread(() =>
            {
                while (true)
                {
                    try { System.IO.File.WriteAllText(path, Waits.ToString(System.Globalization.CultureInfo.InvariantCulture)); } catch (System.IO.IOException) { }
                    Thread.Sleep(100);
                }
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        }

        // As the pipe's thread does with each snapshot, only more often
        if (Environment.GetEnvironmentVariable("TFC_POKE") == "1")
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            new Thread(() =>
            {
                while (true)
                {
                    queue.TryEnqueue(static () => { });
                    Thread.Sleep(1);
                }
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        }

        if (!int.TryParse(Environment.GetEnvironmentVariable("TFC_CONTEND"), out var threads)) return;
        for (var i = 0; i < threads; i++)
        {
            new Thread(static () =>
            {
                while (true) _ = Windows.Data.Json.JsonValue.CreateNumberValue(1);
            }) { IsBackground = true }.Start();
        }
    }

    private readonly DispatcherQueue _queue;

    public UiThreadContext(DispatcherQueue queue)
    {
        _queue = queue;
        SetWaitNotificationRequired(); // so that .NET calls Wait
    }

    public override void Post(SendOrPostCallback d, object? state) => _queue.TryEnqueue(() =>
    {
        try
        {
            d(state);
        }
        catch (Exception exception) when (Crash.With(exception))
        {
        }
    });

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public override SynchronizationContext CreateCopy() => new UiThreadContext(_queue);

    /// <summary>
    /// Waits, for a lock most of all. .NET would handle window messages meanwhile, and WinUI ends the app when one of its own
    /// comes while it is still busy with another, e.g. loading a page. Locks are behind every WinRT object that the app uses:
    /// .NET keeps them in a cache, from which its finalizer thread removes the ones that are gone.
    /// </summary>
    public override int Wait(nint[] waitHandles, bool waitAll, int millisecondsTimeout)
    {
        Interlocked.Increment(ref Waits);
        if (Pumps) return WaitHelper(waitHandles, waitAll, millisecondsTimeout);
        var result = WaitForMultipleObjects(waitHandles.Length, waitHandles, waitAll, millisecondsTimeout);
        return result == WaitFailed ? throw new Win32Exception() : result;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int WaitForMultipleObjects(int count, nint[] handles, [MarshalAs(UnmanagedType.Bool)] bool waitAll, int milliseconds);
}
