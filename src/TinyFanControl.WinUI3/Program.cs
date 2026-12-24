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

    /// <summary>Shows the app in this language, e.g. de-DE, rather than in that of Windows: to check or measure a translation.</summary>
    private const string LanguageVariable = "TINYFANCONTROL_LANGUAGE";

    [STAThread]
    private static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        // Before anything is looked up. It lasts as long as the process: an unpackaged app's isn't saved.
        if (Environment.GetEnvironmentVariable(LanguageVariable) is { Length: > 0 } language)
        {
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;

            // WinUI looks up its own texts, such as a switch's "On", in the language Windows has for the process.
            _ = SetProcessPreferredUILanguages(MuiLanguageName, language + "\0", out _);
        }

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
            UiThreadContext.Contend();
            SynchronizationContext.SetSynchronizationContext(new UiThreadContext(DispatcherQueue.GetForCurrentThread()));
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

    private const uint MuiLanguageName = 0x8;

    /// <param name="languages">The languages' names, each ending in a null character, and one more at the end.</param>
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessPreferredUILanguages(uint flags, string languages, out uint count);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
