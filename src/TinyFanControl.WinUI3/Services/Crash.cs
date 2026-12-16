using System;
using System.Threading;
using Microsoft.UI.Dispatching;

namespace TinyFanControl.WinUI3.Services;

/// <summary>Ends the app on an exception that nothing caught, so that Windows' event log has the exception.</summary>
/// <remarks>
/// The app ends either way. WinUI ends it with 0xC000027B, and the exception is then nowhere to be found: one that a
/// <see cref="DispatcherQueue"/> runs into never reaches Application.UnhandledException.
/// </remarks>
internal static class Crash
{
    /// <summary>For a <c>catch … when</c>: run there, the crash dump has the stack that threw.</summary>
    public static bool With(Exception exception)
    {
        Environment.FailFast("The app failed.", exception);
        return false;
    }

    /// <summary>Wraps what is given to a <see cref="DispatcherQueue"/>. What is queued often is wrapped only once.</summary>
    public static DispatcherQueueHandler Guard(Action action) => () =>
    {
        try
        {
            action();
        }
        catch (Exception exception) when (With(exception))
        {
        }
    };

    /// <summary>
    /// What continues an <c>await</c> on the UI thread, and so gets the exceptions of an <c>async void</c>: WinUI's own
    /// <see cref="DispatcherQueueSynchronizationContext"/>, but guarded. It allocates no more than that one.
    /// </summary>
    public sealed class ReportingContext(DispatcherQueue queue) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => queue.TryEnqueue(() =>
        {
            try
            {
                d(state);
            }
            catch (Exception exception) when (With(exception))
            {
            }
        });

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

        public override SynchronizationContext CreateCopy() => new ReportingContext(queue);
    }
}
