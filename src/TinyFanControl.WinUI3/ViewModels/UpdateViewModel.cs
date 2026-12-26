using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>What the main window says about an update, in an InfoBar.</summary>
/// <param name="Action">The label of the button that installs it, or null for none.</param>
/// <param name="Percent">How far it is, 0 when that isn't known, or null without a progress bar.</param>
public sealed record UpdateNotice(
    InfoBarSeverity Severity,
    string Title,
    string Message = "",
    string? Action = null,
    int? Percent = null)
{
    public bool HasAction => Action is not null;

    public bool HasProgress => Percent is not null;

    public bool IsIndeterminate => Percent is 0;

    public double Progress => Percent ?? 0;

    /// <summary>What goes on can't be dismissed, only what is to be read or decided.</summary>
    public bool IsClosable => !HasProgress;
}

/// <summary>
/// What the app shows and asks of the service's updater. The main view model keeps the one instance and feeds it from the
/// same snapshots as the rest. A service that isn't installed has no updater; then there is nothing to show, and nothing
/// is asked.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    /// <summary>How long an install may take the service away. One that stays away longer is really gone.</summary>
    private static readonly TimeSpan InstallPatience = TimeSpan.FromMinutes(3);

    private readonly TinyFanControlService _service;

    private ControlState _state = ControlState.Initial;
    private bool _automaticChecks;
    private int _checksBeingSet;

    /// <summary>While an install the user started is running: the window may be hidden, but the app has to see when to close.</summary>
    private IDisposable? _polling;

    /// <summary>Runs while the service is away during that install: one that stays away has no news, so no sync would notice.</summary>
    private DispatcherQueueTimer? _patience;

    // Why the service couldn't even be asked. Whatever fails later is in its status.
    private string? _checkFailure;
    private string? _installFailure;

    /// <summary>What the notice isn't for anymore: all there was to say when the user closed it.</summary>
    private (string? Error, string? Version, bool JustUpdated) _dismissed;

    public UpdateViewModel(TinyFanControlService service) => _service = service;

    /// <summary>The service is about to replace every file, the app's too, so the app has to exit. It is opened again afterwards.</summary>
    public event Action? Installing;

    /// <summary>The service has been away for longer than an install takes: <see cref="IsInstalling"/> ended without news from it.</summary>
    public event Action? InstallLost;

    /// <summary>Whether the service updates itself at all. While it doesn't, everything here is off or empty.</summary>
    [ObservableProperty]
    public partial bool HasUpdater { get; private set; }

    /// <summary>The updater does something now, asked for or not.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>The service can be asked to check or install now.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    public partial bool IsReady { get; private set; }

    /// <summary>The newer version there is, e.g. "1.3.0", or null. The last one known, also while it is being installed.</summary>
    [ObservableProperty]
    public partial string? AvailableVersion { get; private set; }

    /// <summary>That there is a version to install, in one line for the tray; otherwise empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailable))]
    public partial string AvailableText { get; private set; } = "";

    public bool HasAvailable => AvailableText.Length > 0;

    /// <summary>What the main window says, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial UpdateNotice? Notice { get; private set; }

    public bool HasNotice => Notice is not null;

    /// <summary>Whether an install the user started is running. The service goes away for it, which is then no failure.</summary>
    public bool IsInstalling => _polling is not null;

    // For Settings.

    /// <summary>Whether the service looks for updates unasked. Setting it asks the service, and it goes back if that fails.</summary>
    public bool AutomaticChecks
    {
        get => _automaticChecks;
        set
        {
            if (SetProperty(ref _automaticChecks, value)) SendAutomaticChecks(value);
        }
    }

    [ObservableProperty]
    public partial bool CanSetAutomaticChecks { get; private set; }

    /// <summary>Why <see cref="AutomaticChecks"/> couldn't be set, or null.</summary>
    [ObservableProperty]
    public partial string? AutomaticChecksError { get; private set; }

    /// <summary>What the updater does or last found, e.g. "Checking for updates…" or "Up to date"; empty when it hasn't checked.</summary>
    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    /// <summary>E.g. "Last checked today at 10:30".</summary>
    [ObservableProperty]
    public partial string LastCheckedText { get; private set; } = "";

    /// <summary>Why the last check failed, or null. Also one that nobody asked for, e.g. while offline.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCheckError))]
    public partial string? CheckError { get; private set; }

    public bool HasCheckError => CheckError is not null;

    /// <summary>Asks the service to download and install the latest version. To be confirmed by the user first: it closes the app.</summary>
    public async Task InstallAsync()
    {
        _installFailure = null;
        _dismissed = default;
        try
        {
            await _service.InstallUpdateAsync();

            // Only now: until the service has answered, a poll would find nothing being installed.
            _polling ??= _service.BeginPolling();
        }
        catch (Exception ex)
        {
            _installFailure = ex.Message;
            RefreshNotice();
        }
    }

    /// <summary>Closes the notice, until there is something else to say.</summary>
    public void Dismiss()
    {
        _installFailure = null;
        _dismissed = ToSay();
        RefreshNotice();
    }

    private DateTime _lastSyncedDate;

    /// <summary>Pulls the service's latest state in. UI thread only.</summary>
    internal void Sync(ControlState state)
    {
        // Even without news: the switch has to go back when the service couldn't set it.
        if (_checksBeingSet == 0) SetProperty(ref _automaticChecks, state.Update is { AutomaticChecks: true }, nameof(AutomaticChecks));

        var today = DateTime.Today;
        if (state.Connection == _state.Connection &&
            Equals(state.Update, _state.Update) &&
            _lastSyncedDate == today)
        {
            return;
        }

        _lastSyncedDate = today;
        var wasInstalling = _state.Update?.Phase is UpdatePhaseDto.Installing;
        _state = state;

        var status = state.Update;
        var connected = state.Connection == ConnectionStatus.Connected;
        FollowInstall(connected, status?.Phase);

        HasUpdater = status is not null;
        IsBusy = connected && status is { Phase: not UpdatePhaseDto.Idle };
        IsReady = connected && status is { Phase: UpdatePhaseDto.Idle };
        AvailableVersion = status?.AvailableVersion;
        AvailableText = connected && status is { AvailableVersion: { } version, Phase: UpdatePhaseDto.Idle or UpdatePhaseDto.Checking }
            ? Strings.VersionAvailable.With(version)
            : "";

        CanSetAutomaticChecks = connected && HasUpdater;

        if (status is { Phase: UpdatePhaseDto.Checking }) _checkFailure = null;
        CheckError = _checkFailure ?? status?.CheckError;
        StatusText = connected ? DescribeStatus(status) : "";
        LastCheckedText = DescribeLastCheck(status);

        RefreshNotice();

        if (status is { Phase: UpdatePhaseDto.Installing } && !wasInstalling) Installing?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(IsReady))]
    private async Task CheckAsync()
    {
        _checkFailure = CheckError = null;
        try
        {
            await _service.CheckForUpdatesAsync();
        }
        catch (Exception ex)
        {
            _checkFailure = CheckError = ex.Message;
        }
    }

    private async void SendAutomaticChecks(bool on)
    {
        AutomaticChecksError = null;
        _checksBeingSet++;
        try
        {
            await _service.SetUpdateChecksAsync(on);
        }
        catch (Exception ex)
        {
            AutomaticChecksError = ex.Message;
        }
        finally
        {
            _checksBeingSet--;
        }

        Sync(_service.State);
    }

    /// <summary>Stops polling for an install once it is over, or its service has been gone for too long.</summary>
    private void FollowInstall(bool connected, UpdatePhaseDto? phase)
    {
        if (_polling is null) return;

        if (connected)
        {
            _patience?.Stop();
            if (phase is not (UpdatePhaseDto.Downloading or UpdatePhaseDto.Installing)) StopPolling();
            return;
        }

        if (_patience is null)
        {
            _patience = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _patience.Interval = InstallPatience;
            _patience.IsRepeating = false;
            _patience.Tick += (_, _) => Crash.Guard(GiveUp)();
        }

        _patience.Start();
    }

    private void GiveUp()
    {
        StopPolling();
        RefreshNotice();
        InstallLost?.Invoke();
    }

    private void StopPolling()
    {
        _polling?.Dispose();
        _polling = null;
    }

    private (string? Error, string? Version, bool JustUpdated) ToSay()
    {
        // Without the service, there is no telling whether what it last said still holds.
        var status = _state.Connection == ConnectionStatus.Connected ? _state.Update : null;
        return (_installFailure ?? status?.InstallError, status?.AvailableVersion, status is { JustUpdated: true });
    }

    private void RefreshNotice()
    {
        if (DescribeProgress() is { } progress)
        {
            _dismissed = default;
            Notice = progress;
            return;
        }

        var (error, version, justUpdated) = ToSay();
        if (error is not null && error != _dismissed.Error)
        {
            Notice = new UpdateNotice(InfoBarSeverity.Error, Strings.UpdateFailed, error, Action: Strings.UpdateRetry);
        }
        else if (version is not null && version != _dismissed.Version)
        {
            Notice = new UpdateNotice(InfoBarSeverity.Informational, Strings.VersionAvailable.With(version), Action: Strings.Install);
        }
        else if (justUpdated && !_dismissed.JustUpdated)
        {
            Notice = new UpdateNotice(InfoBarSeverity.Success, Strings.UpdatedTo.With(_state.Update?.CurrentVersion));
        }
        else
        {
            Notice = null;
        }
    }

    /// <summary>What to say about the install that is running, or null.</summary>
    private UpdateNotice? DescribeProgress()
    {
        var connected = _state.Connection == ConnectionStatus.Connected;
        return _state.Update switch
        {
            { Phase: UpdatePhaseDto.Downloading, Percent: < 100 and var percent } when connected =>
                new(InfoBarSeverity.Informational, AvailableVersion is { } version ? Strings.DownloadingVersion.With(version) : Strings.DownloadingUpdate, Strings.ClosesWhenDone, Percent: percent),
            { Phase: UpdatePhaseDto.Downloading or UpdatePhaseDto.Installing } when connected || IsInstalling =>
                new(InfoBarSeverity.Informational, AvailableVersion is { } version ? Strings.InstallingVersion.With(version) : Strings.InstallingUpdate, Strings.ClosesAndReopens, Percent: 0),
            _ => null,
        };
    }

    private static string DescribeStatus(UpdateStatusDto? status) => status switch
    {
        null => "",
        { Phase: UpdatePhaseDto.Checking } => Strings.CheckingForUpdates,
        { Phase: UpdatePhaseDto.Downloading } => Strings.DownloadingStatus,
        { Phase: UpdatePhaseDto.Installing or UpdatePhaseDto.Finishing } => Strings.InstallingStatus,
        { AvailableVersion: { } version } => Strings.VersionAvailable.With(version),
        { LastChecked: not null } => Strings.UpToDate,
        _ => "",
    };

    private static string DescribeLastCheck(UpdateStatusDto? status)
    {
        if (status is null) return "";
        if (status.LastChecked?.LocalDateTime is not { } time) return Strings.NotCheckedYet;

        return (time.Date == DateTime.Today ? Strings.LastCheckedToday : Strings.LastChecked).With(time);
    }
}
