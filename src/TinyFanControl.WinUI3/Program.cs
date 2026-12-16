using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using TinyFanControl.WinUI3.Services;
using Windows.ApplicationModel.Activation;

namespace TinyFanControl.WinUI3;

/// <summary>
/// Single entry point. The first process owns the tray icon; later launches hand their activation to it and exit.
/// </summary>
public static partial class Program
{
    private const string InstanceKey = "TinyFanControl.WinUI3";

    [STAThread]
    private static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        // A debug snapshot run must not hand itself to (or block) an instance the developer is using.
        var mainInstance = AppInstance.FindOrRegisterForKey(DebugSnapshot.IsRequested ? $"{InstanceKey}.Snapshot.{Environment.ProcessId}" : InstanceKey);
        if (!mainInstance.IsCurrent)
        {
            RedirectToMainInstance(mainInstance);
            return;
        }

        mainInstance.Activated += OnRedirectedActivation;

        Application.Start(static callbackParams =>
        {
            SynchronizationContext.SetSynchronizationContext(new Crash.ReportingContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
    }

    private static void RedirectToMainInstance(AppInstance mainInstance)
    {
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();

        // Let the running instance bring its window to the foreground.
        _ = AllowSetForegroundWindow(mainInstance.ProcessId);

        // Redirect from a worker thread; the STA main thread keeps pumping COM while it waits.
        Task.Run(() => mainInstance.RedirectActivationToAsync(activation).AsTask()).Wait();
    }

    private static void OnRedirectedActivation(object? sender, AppActivationArguments args)
    {
        var commandLine = args.Data is ILaunchActivatedEventArgs launch ? launch.Arguments : null;
        var options = StartupOptions.FromCommandLine(commandLine);
        App.UiDispatcher?.TryEnqueue(Crash.Guard(() => App.Instance?.Activate(options)));
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
