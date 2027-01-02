using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using Windows.System;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>What was asked for on the page and is running now.</summary>
public enum ServiceActivity
{
    None,
    Checking,
    Starting,
    Restarting,
}

/// <summary>How the last thing that was asked for on the page went wrong.</summary>
public enum ServiceActionResult
{
    None,

    /// <summary>The user declined Windows' administrator prompt.</summary>
    Declined,
    StartFailed,
    RestartFailed,

    /// <summary>Windows started the service, but it doesn't answer.</summary>
    NoAnswer,

    /// <summary>Windows started the service, but it ended.</summary>
    StoppedAgain,

    ServicesNotOpened,
    BrowserNotOpened,
}

/// <summary>What the page says about a problem.</summary>
/// <param name="Action">The label of the button that most likely helps. Empty when there is nothing to do but check again.</param>
/// <param name="AsksForAdministrator">Whether Windows asks for an administrator before it does that.</param>
public sealed record ServiceAdvice(string Title, string Text, string Action = "", bool AsksForAdministrator = false)
{
    /// <summary>The button's label for a screen reader, which doesn't see the shield.</summary>
    public string ActionName => AsksForAdministrator ? Strings.ServiceAsksForAdministrator.With(Action) : Action;

    public ServiceSteps Steps { get; init; } = new();
}

/// <summary>What else to do, in order; empty for nothing.</summary>
public sealed record ServiceSteps(string Heading = "", string First = "", string Second = "");

/// <summary>The page for a service that can't be reached: what is wrong, and what can be done from here.</summary>
public sealed partial class ServiceUnavailableViewModel(TinyFanControlService service) : ObservableObject
{
    /// <summary>How long a service that was just started may take to answer: it opens its hardware before it listens.</summary>
    private static readonly TimeSpan AnswerPatience = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan AnswerInterval = TimeSpan.FromSeconds(1);

    private static readonly Uri Download = new($"{Feedback.Repository}/releases/latest");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Advice), nameof(IsWaiting))]
    public partial ServiceProblem Problem { get; private set; }

    public ServiceAdvice Advice => Problem switch
    {
        ServiceProblem.Stopped =>
            new(Strings.ServiceStoppedTitle, Strings.ServiceStoppedText, Strings.ServiceStart, AsksForAdministrator: true) { Steps = IfNot },
        ServiceProblem.NotAnswering =>
            new(Strings.ServiceNotAnsweringTitle, Strings.ServiceNotAnsweringText, Strings.ServiceRestart, AsksForAdministrator: true) { Steps = IfNot },
        ServiceProblem.Disabled => new(Strings.ServiceDisabledTitle, Strings.ServiceDisabledText, Strings.ServiceOpenServices)
        {
            Steps = new(Strings.ServiceThen, Strings.ServiceDisabledStep1, Strings.ServiceDisabledStep2),
        },
        ServiceProblem.Starting => new(Strings.ServiceStartingTitle, Strings.ServiceStartingText),
        ServiceProblem.NotInstalled => new(Strings.ServiceNotInstalledTitle, Strings.ServiceNotInstalledText, Strings.ServiceDownload),
        ServiceProblem.VersionMismatch => new(Strings.ServiceMismatchTitle, Strings.ServiceMismatchText, Strings.ServiceDownload),
        _ => new(Strings.ServiceUnknownTitle, Strings.ServiceUnknownText) { Steps = IfNot },
    };

    private static ServiceSteps IfNot => new(Strings.ServiceIfNot, Strings.ServiceStepDiagnose, Strings.ServiceStepReport);

    /// <summary>What the last request ran into, in English as the client says it.</summary>
    [ObservableProperty]
    public partial string Error { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivityText), nameof(IsIdle), nameof(IsWaiting))]
    [NotifyCanExecuteChangedFor(nameof(FixCommand), nameof(CheckCommand))]
    public partial ServiceActivity Activity { get; private set; }

    public string ActivityText => Activity switch
    {
        ServiceActivity.Checking => Strings.ServiceIsBeingChecked,
        ServiceActivity.Starting => Strings.ServiceIsBeingStarted,
        ServiceActivity.Restarting => Strings.ServiceIsBeingRestarted,
        _ => "",
    };

    public bool IsIdle => Activity == ServiceActivity.None;

    /// <summary>Whether something is going on, here or in Windows, that may bring the service back.</summary>
    public bool IsWaiting => !IsIdle || Problem == ServiceProblem.Starting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultText), nameof(ResultSeverity), nameof(HasResult))]
    public partial ServiceActionResult LastResult { get; private set; }

    public string ResultText => LastResult switch
    {
        ServiceActionResult.Declined => Strings.ServiceStartDeclined,
        ServiceActionResult.StartFailed => Strings.ServiceStartFailed,
        ServiceActionResult.RestartFailed => Strings.ServiceRestartFailed,
        ServiceActionResult.NoAnswer => Strings.ServiceStartedNoAnswer,
        ServiceActionResult.StoppedAgain => Strings.ServiceStoppedAgain,
        ServiceActionResult.ServicesNotOpened => Strings.ServicesNotOpened,
        ServiceActionResult.BrowserNotOpened => Strings.ServiceDownloadAt.With($"{Download.Host}{Download.AbsolutePath}"),
        _ => "",
    };

    public InfoBarSeverity ResultSeverity => LastResult switch
    {
        ServiceActionResult.Declined => InfoBarSeverity.Informational,
        ServiceActionResult.NoAnswer => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Error,
    };

    public bool HasResult => LastResult != ServiceActionResult.None;

    /// <summary>Pulls the latest state in. UI thread only.</summary>
    internal void Sync(ControlState state)
    {
        // A service being started goes through several problems, which the page would otherwise flick through.
        if (Activity is ServiceActivity.Starting or ServiceActivity.Restarting) return;

        // What went wrong with one problem says nothing about the next, nor once the service is back.
        if (state.Problem != Problem) LastResult = ServiceActionResult.None;
        if (state.Problem is not { } problem) return;

        Problem = problem;
        Error = state.Error ?? "";
    }

    /// <summary>Does what <see cref="ServiceAdvice.Action"/> says.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task FixAsync() => Problem switch
    {
        ServiceProblem.Stopped => RunAsync(ServiceActivity.Starting, service.StartAsync, ServiceActionResult.StartFailed),
        ServiceProblem.NotAnswering => RunAsync(ServiceActivity.Restarting, service.RestartAsync, ServiceActionResult.RestartFailed),
        ServiceProblem.Disabled => OpenServicesAsync(),
        ServiceProblem.NotInstalled or ServiceProblem.VersionMismatch => DownloadAsync(),
        _ => Task.CompletedTask,
    };

    /// <summary>Asks the service again now, rather than at the next poll.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task CheckAsync()
    {
        LastResult = ServiceActionResult.None;
        Activity = ServiceActivity.Checking;
        await service.RefreshAsync();
        Activity = ServiceActivity.None;
    }

    private async Task OpenServicesAsync()
    {
        try
        {
            var services = Path.Combine(Environment.SystemDirectory, "services.msc");

            // An administrator prompt that comes with it holds up the call until it is answered.
            await Task.Run(() => Process.Start(new ProcessStartInfo(services) { UseShellExecute = true })?.Dispose());
        }
        catch (Win32Exception)
        {
            // Also when the user declines the prompt.
            Report(ServiceActionResult.ServicesNotOpened);
        }
    }

    private async Task DownloadAsync()
    {
        if (!await Launcher.LaunchUriAsync(Download)) Report(ServiceActionResult.BrowserNotOpened);
    }

    private void Report(ServiceActionResult result)
    {
        // Through None, so that the same failure shows, and is read out, again.
        LastResult = ServiceActionResult.None;
        LastResult = result;
    }

    /// <summary>Debug snapshots only: shows an activity or a result by name, without doing anything.</summary>
    internal void DebugSetAction(string name)
    {
        if (Enum.TryParse<ServiceActivity>(name, true, out var activity)) Activity = activity;
        else LastResult = Enum.Parse<ServiceActionResult>(name, true);
    }

    private async Task RunAsync(ServiceActivity activity, Func<Task<bool>> action, ServiceActionResult failure)
    {
        LastResult = ServiceActionResult.None;
        Activity = activity;

        // Goes on if the window is closed to the tray meanwhile, and closes the connection in the end.
        using var polling = service.BeginPolling();
        var result = failure;
        try
        {
            if (await action())
            {
                result = await WaitForAnswerAsync();
            }
            else
            {
                // Windows also says no when the service runs already, e.g. restarted by itself during the prompt.
                await service.RefreshAsync();
            }
        }
        catch (OperationCanceledException)
        {
            result = ServiceActionResult.Declined;
        }
        catch (Win32Exception)
        {
        }

        Activity = ServiceActivity.None;
        Sync(service.State);
        LastResult = service.State.Connection == ConnectionStatus.Connected ? ServiceActionResult.None : result;
    }

    private async Task<ServiceActionResult> WaitForAnswerAsync()
    {
        var waited = Stopwatch.StartNew();
        do
        {
            await service.RefreshAsync();
            if (service.State.Connection == ConnectionStatus.Connected) return ServiceActionResult.None;
            await Task.Delay(AnswerInterval);
        }
        while (waited.Elapsed < AnswerPatience);

        return service.State.Problem == ServiceProblem.Stopped ? ServiceActionResult.StoppedAgain : ServiceActionResult.NoAnswer;
    }
}
