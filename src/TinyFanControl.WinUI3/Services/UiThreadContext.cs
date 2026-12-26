using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Dispatching;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// What continues an <c>await</c> on the UI thread, and so gets the exceptions of an <c>async void</c>: WinUI's own
/// <see cref="DispatcherQueueSynchronizationContext"/>, but guarded, and with its own way to wait. Its <see cref="Post"/>
/// allocates no more than that one's.
/// </summary>
internal sealed partial class UiThreadContext : SynchronizationContext
{
    private const int WaitFailed = -1;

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
    /// Waits, for a lock most of all, without handling messages. .NET would handle them on this thread, and WinUI ends the app
    /// when one of its own comes while it is still busy with another: https://github.com/microsoft/microsoft-ui-xaml/issues/11099.
    /// It isn't enough to avoid locks in the app, as .NET takes one to look up any WinRT object.
    /// </summary>
    /// <remarks>Microsoft has fixed WinUI, but not in a stable release yet: TODO.md says what to do once one has the fix.</remarks>
    public override int Wait(nint[] waitHandles, bool waitAll, int millisecondsTimeout)
    {
        var result = WaitForMultipleObjects(waitHandles.Length, waitHandles, waitAll, millisecondsTimeout);
        return result == WaitFailed ? throw new Win32Exception() : result;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int WaitForMultipleObjects(int count, nint[] handles, [MarshalAs(UnmanagedType.Bool)] bool waitAll, int milliseconds);
}
