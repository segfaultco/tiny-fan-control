using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>What the main window shows under its title bar.</summary>
public enum AppPage
{
    /// <summary>Nothing yet: the service hasn't been heard from, nor given up on.</summary>
    Blank,

    /// <summary>The service can't be reached, and what to do about it.</summary>
    ServiceUnavailable,

    /// <summary>The curves or, while it is open, the machine setup.</summary>
    Workspace,
}

/// <summary>
/// App-wide view state shared by the main window and the tray flyout. Lives as long as the app, so the
/// selection and unsaved drafts survive closing and reopening the window.
/// </summary>
/// <remarks>
/// Curves come first: each curve reads one sensor and drives a set of fans. Fans that no curve drives are listed
/// apart, as unassigned. A curve or fan can be selected.
/// </remarks>
public sealed partial class MainViewModel : ObservableObject
{
    /// <remarks>Must be created on the UI thread.</remarks>
    public MainViewModel(TinyFanControlService service, MachineProfileStore profiles, AppSettingsStore settings)
    {
        Service = service;
        Updates = new UpdateViewModel(service);
        ServiceUnavailable = new ServiceUnavailableViewModel(service);
        Settings = new SettingsViewModel(settings);
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.TemperatureUnit)) RefreshUnit();
        };
        _profiles = profiles;
        try
        {
            Profile = profiles.Rehydrate();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            IsProfileUnread = true;
        }

        FirstCurve = new FirstCurveViewModel(this);
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        _lostPatience = dispatcher.CreateTimer();
        _lostPatience.Interval = LostPatience;
        _lostPatience.IsRepeating = false;
        _lostPatience.Tick += (_, _) => Crash.Guard(() =>
        {
            // A tick that was already queued still comes after Stop.
            if (IsWindowShown && IsDisconnected) Page = AppPage.ServiceUnavailable;
        })();
        var sync = Crash.Guard(Sync);
        service.Changed += () =>
        {
            if (Interlocked.Exchange(ref _syncQueued, 1) == 0)
            {
                dispatcher.TryEnqueue(sync);
            }
        };
        Updates.InstallLost += Sync;
        Sync();
    }

    /// <summary>
    /// How long a service that answered before may be away until the window gives up on it. Windows starts a crashed one again
    /// after 5 s, and the poll that finds it back comes at most 14 s after the one that missed it.
    /// </summary>
    private static readonly TimeSpan LostPatience = TimeSpan.FromSeconds(15);

    private readonly DispatcherQueueTimer _lostPatience;
    private readonly MachineProfileStore _profiles;
    private Task _savingProfile = Task.CompletedTask;
    private int _syncQueued;

    /// <summary>Whether a fan came or went, or the setup was saved, since the fans were told where they sit.</summary>
    private bool _placementsDirty;

    public TinyFanControlService Service { get; }

    /// <summary>The machine and fan places from the setup, or null before the setup first finishes or is skipped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MachineKind), nameof(MachineName))]
    public partial MachineProfile? Profile { get; private set; }

    /// <summary>
    /// Whether there is a saved setup that couldn't be read when the app started. It isn't a first run then, whose setup
    /// opens by itself and saves even when skipped.
    /// </summary>
    public bool IsProfileUnread { get; }

    /// <summary>The machine setup while it is open, otherwise null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetupOpen))]
    public partial SetupViewModel? Setup { get; private set; }

    public bool IsSetupOpen => Setup is not null;

    /// <summary>Whether the main window can be seen: neither closed to the tray nor minimized. Set by the window.</summary>
    /// <remarks>
    /// The service is polled, and progress animates (see <see cref="Motion.WhileShown"/>), only while it can. Hidden or
    /// minimized, nothing in it runs: a search or test it started goes on in the service, and it catches up when it shows.
    /// </remarks>
    [ObservableProperty]
    public partial bool IsWindowShown { get; set; }

    private IDisposable? _polling;

    /// <summary>Whether the tray flyout is currently open and showing 30 s traces.</summary>
    public bool IsTrayFlyoutOpen
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (value) Sync();
        }
    }

    /// <summary>Whether the hardware flyout in the sidebar is currently open.</summary>
    public bool IsHardwareFlyoutOpen
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (value) RefreshHardware();
        }
    }

    /// <summary>Fills the lanes before the flyout opens, which sizes it.</summary>
    internal void RefreshTrayLanes()
    {
        Sync();
        foreach (var curve in Curves) curve.UpdateLanes();
    }

    internal void RefreshHardware() => Hardware.Sync(Service.State);

    partial void OnIsWindowShownChanged(bool value)
    {
        Motion.SetWindowShown(value);

        if (value)
        {
            _polling ??= Service.BeginPolling();
            Sync();
            return;
        }

        _polling?.Dispose();
        _polling = null;
        _lostPatience.Stop();

        // Nobody is left to see which fan it is, only to hear it.
        Setup?.Finder.Stop();
    }

    public MachineKind MachineKind => Profile?.Kind ?? MachineKind.Tower;

    public string MachineName => Machines.Name(MachineKind);

    /// <summary>Placed fans for the sidebar's little model, with their live speeds.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Controls.ModelFan> MachineFans { get; private set; } = [];

    /// <summary>The sidebar's line under the machine name, e.g. "4 of 6 fans placed".</summary>
    [ObservableProperty]
    public partial string MachineSummary { get; private set; } = "";

    /// <summary>Opens the machine setup, starting from the saved profile when there is one.</summary>
    public void OpenSetup()
    {
        if (Setup is null) Setup = new SetupViewModel(this, Profile, Profile?.Kind ?? GuessMachineKind());
    }

    /// <summary>Closes the setup, saving it as the machine profile when <paramref name="save"/> is set.</summary>
    /// <remarks>Does nothing while it is being saved already.</remarks>
    /// <exception cref="IOException">The profile couldn't be written; the setup stays open.</exception>
    public async Task CloseSetupAsync(bool save)
    {
        if (Setup is not { } setup || !_savingProfile.IsCompleted) return;

        if (save)
        {
            var profile = setup.ToProfile();
            _savingProfile = _profiles.PersistAsync(profile);
            await _savingProfile;
            Profile = profile;
            _placementsDirty = true;
        }

        setup.Leave();
        Setup = null;
        Sync();
    }

    /// <summary>Waits until the settings and the setup are saved, or couldn't be. Never fails.</summary>
    public async Task WhenSavedAsync()
    {
        await Settings.Saving;
        await _savingProfile.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
    }

    /// <summary>Debug snapshots only: opens the setup on <paramref name="kind"/>, as on a first run when asked.</summary>
    internal void DebugOpenSetup(bool firstRun, MachineKind kind)
    {
        var profile = firstRun ? null : Profile is { } saved ? saved with { Kind = kind } : null;
        Setup = new SetupViewModel(this, profile, kind);
    }

    /// <summary>A battery means a laptop is the likelier answer; the user can always change it.</summary>
    private static MachineKind GuessMachineKind()
    {
        try
        {
            return Windows.System.Power.PowerManager.BatteryStatus == Windows.System.Power.BatteryStatus.NotPresent
                ? MachineKind.Tower
                : MachineKind.Laptop;
        }
        catch (Exception)
        {
            return MachineKind.Tower;
        }
    }

    public ObservableCollection<CurveViewModel> Curves { get; } = [];

    /// <summary>Every fan the service reports, in its order.</summary>
    public ObservableCollection<FanViewModel> Fans { get; } = [];

    /// <summary>Fans that no curve drives, in service order.</summary>
    public ObservableCollection<FanViewModel> UnassignedFans { get; } = [];

    public ObservableCollection<SensorViewModel> Sensors { get; } = [];

    /// <summary>The firmware's thermal profiles, in its order.</summary>
    public ObservableCollection<ThermalProfileViewModel> Profiles { get; } = [];

    /// <summary>The profile the firmware runs, or null when it reports none.</summary>
    [ObservableProperty]
    public partial ThermalProfileViewModel? ActiveProfile { get; private set; }

    [ObservableProperty]
    public partial bool HasProfiles { get; private set; }

    /// <summary>The error from the last profile change, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfileError))]
    public partial string? ProfileError { get; private set; }

    public bool HasProfileError => ProfileError is not null;

    /// <summary>The backends the service knows, shown in the hardware flyout.</summary>
    public HardwareViewModel Hardware { get; } = new();

    /// <summary>The app's own settings, changed in the Settings dialog.</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>The service's updater, for the notice in the window and the tray.</summary>
    public UpdateViewModel Updates { get; }

    /// <summary>What to do about a service that can't be reached.</summary>
    public ServiceUnavailableViewModel ServiceUnavailable { get; }

    /// <summary>What the main window shows. Blank until the service first answers or turns out not to.</summary>
    [ObservableProperty]
    public partial AppPage Page { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(IsDisconnected))]
    public partial ConnectionStatus Connection { get; set; }

    /// <summary>The connection as the indicator shows it: a service that Windows is starting is still connecting.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionText))]
    public partial ConnectionStatus IndicatedConnection { get; private set; }

    [ObservableProperty]
    public partial string? ConnectionError { get; set; }

    /// <summary>The curve or fan shown in the detail pane.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedCurve), nameof(SelectedFan), nameof(ShowEmptyState))]
    public partial object? SelectedItem { get; set; }

    public CurveViewModel? SelectedCurve => SelectedItem as CurveViewModel;

    public FanViewModel? SelectedFan => SelectedItem as FanViewModel;

    public bool IsConnected => Connection == ConnectionStatus.Connected;

    public bool IsDisconnected => Connection == ConnectionStatus.Disconnected;

    /// <summary>Still waiting for the first answer, with nothing to show yet.</summary>
    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial bool HasNoCurves { get; private set; }

    /// <summary>The detail pane invites creating a first curve while there is none and nothing is picked.</summary>
    public bool ShowEmptyState => HasNoCurves && SelectedItem is null;

    /// <summary>What the empty detail pane shows of this machine, to invite a first curve.</summary>
    public FirstCurveViewModel FirstCurve { get; }

    // The pane is only refreshed while it shows, so it catches up when clearing the selection brings it back.
    partial void OnSelectedItemChanged(object? value)
    {
        if (ShowEmptyState) FirstCurve.RefreshLive();
        SelectedCurve?.RefreshChartIfNeeded();
    }

    [ObservableProperty]
    public partial bool HasNoFans { get; private set; }

    [ObservableProperty]
    public partial bool HasUnassignedFans { get; private set; }

    [ObservableProperty]
    public partial string UnassignedHeader { get; private set; } = "";

    public string ConnectionText => IndicatedConnection switch
    {
        ConnectionStatus.Connected => Strings.Connected,
        ConnectionStatus.Disconnected => Strings.ServiceUnavailable,
        _ => Strings.Connecting,
    };

    public SensorViewModel? FindSensor(string? id) =>
        id is null ? null : Sensors.FirstOrDefault(sensor => string.Equals(sensor.Id, id, StringComparison.OrdinalIgnoreCase));

    public FanViewModel? FindFan(string? id) =>
        id is null ? null : Fans.FirstOrDefault(fan => string.Equals(fan.Id, id, StringComparison.OrdinalIgnoreCase));

    public CurveViewModel? FindCurve(string? id) =>
        id is null ? null : Curves.FirstOrDefault(curve => string.Equals(curve.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Selects a curve, or a fan by id: a fan that follows a curve opens that curve.</summary>
    public void Select(string id)
    {
        if (FindCurve(id) is { } curve)
        {
            SelectedItem = curve;
        }
        else if (FindFan(id) is { } fan)
        {
            SelectedItem = (object?)FindCurve(fan.CurveId) ?? fan;
        }
    }

    /// <summary>A curve name not used yet, built from <paramref name="stem"/>: "CPU", then "CPU 2", ...</summary>
    public string UniqueCurveName(string stem)
    {
        var name = stem;
        for (var i = 2; Curves.Any(curve => string.Equals(curve.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
        {
            name = $"{stem} {i}";
        }

        return name;
    }

    /// <summary>
    /// Switches the firmware to <paramref name="profile"/>. Choosing the profile that already runs asks the service
    /// for nothing, so the picker can follow <see cref="ActiveProfile"/> during a sync without a request.
    /// </summary>
    public async Task SelectProfileAsync(ThermalProfileViewModel profile)
    {
        if (profile.IsActive) return;

        ProfileError = null;
        try
        {
            await Service.SetThermalProfileAsync(profile.Id);
        }
        catch (Exception ex)
        {
            ProfileError = ex.Message;
        }
    }

    /// <summary>The last curve created here, which the chart reveals when it first draws it.</summary>
    private string? _createdCurveId;

    /// <summary>Creates a curve on the service and selects it. Throws when the service rejects it.</summary>
    public async Task CreateCurveAsync(FanCurve curve)
    {
        var id = Guid.NewGuid().ToString();
        _createdCurveId = id;
        await Service.SaveCurveAsync(id, curve);
        Sync();

        if (FindCurve(id) is { } created) SelectedItem = created;
    }

    private CurveViewModel AddCurve(CurveInfo info)
    {
        var curve = new CurveViewModel(this, info);

        // Asked for before anything can draw it: a sync already opens the curve when the page of one of its fans is open.
        if (string.Equals(info.Id, _createdCurveId, StringComparison.OrdinalIgnoreCase)) curve.RequestReveal();
        return curve;
    }

    /// <summary>
    /// Removes a curve on the service. Its fans become unassigned and the selection moves to the first curve left.
    /// Throws when the service rejects it.
    /// </summary>
    public async Task DeleteCurveAsync(CurveViewModel curve)
    {
        await Service.DeleteCurveAsync(curve.Id);
        Sync();
    }

    /// <summary>Pulls the service's latest state into the view models. UI thread only.</summary>
    public void Sync()
    {
        Interlocked.Exchange(ref _syncQueued, 0);

        var state = Service.State;
        Updates.Sync(state);

        // An update the user started takes the service away for a moment, which is no reason to say that it can't be reached.
        var nextConnection = state.Connection == ConnectionStatus.Disconnected && Updates.IsInstalling ? ConnectionStatus.Connecting : state.Connection;
        var connectionChanged = nextConnection != Connection;
        Connection = nextConnection;
        IndicatedConnection = IsDisconnected && state.Problem == ServiceProblem.Starting ? ConnectionStatus.Connecting : nextConnection;
        ConnectionError = state.Error;
        ServiceUnavailable.Sync(state);

        // When neither the main window nor the tray flyout is open (e.g. background update download), skip all visual sync.
        if (!IsWindowShown && !IsTrayFlyoutOpen)
        {
            return;
        }

        if (IsHardwareFlyoutOpen || connectionChanged) Hardware.Sync(state);

        if (state.Connection == ConnectionStatus.Connected)
        {
            // Sensors and fans first: curves look both up by id.
            SyncById(Sensors, state.Sensors, static sensor => sensor.Id, static info => info.Id, static info => new SensorViewModel(info), static (sensor, info) => sensor.Update(info));
            _placementsDirty |= SyncById(Fans, state.Fans, static fan => fan.Id, static info => info.Id, info => new FanViewModel(this, info), static (fan, info) => fan.Update(info));
            SyncById(Curves, state.Curves, static curve => curve.Id, static info => info.Id, AddCurve, static (curve, info) => curve.Update(info));
            SyncById(Profiles, state.Profiles, static profile => profile.Id, static info => info.Id, static info => new ThermalProfileViewModel(info), static (profile, info) => profile.Update(info));
            ActiveProfile = Profiles.FirstOrDefault(profile => profile.IsActive);

            SyncUnassignedFans();
        }
        else if (state.Connection == ConnectionStatus.Disconnected)
        {
            // Keep the curves (and any drafts) but stop showing readings that are no longer live.
            foreach (var sensor in Sensors) sensor.MarkStale();
            foreach (var fan in Fans) fan.MarkStale();
            foreach (var curve in Curves) curve.MarkStale();
        }

        if (_placementsDirty) RefreshPlacements();

        // Every item is synced by now, so live values (like a fan's "Follows CPU") can look each other up. Fans go first:
        // a curve counts the ones that don't follow it.
        foreach (var fan in Fans) fan.RefreshLive();
        foreach (var curve in Curves) curve.RefreshLive();

        // A fan that gets a curve leaves the unassigned list; follow it to its curve.
        if (SelectedItem is FanViewModel { CurveId: { } curveId } && FindCurve(curveId) is { } followed)
        {
            SelectedItem = followed;
        }

        var selectionGone = SelectedItem switch
        {
            CurveViewModel curve => !Curves.Contains(curve),
            FanViewModel fan => !Fans.Contains(fan),
            _ => true,
        };

        if (selectionGone)
        {
            // Never falls back to a fan: with no curves, the pane invites creating one instead.
            SelectedItem = Curves.FirstOrDefault();
        }

        IsLoading = Connection == ConnectionStatus.Connecting && Fans.Count == 0;
        HasNoFans = IsConnected && Fans.Count == 0;
        HasNoCurves = IsConnected && Curves.Count == 0;
        HasProfiles = Profiles.Count > 0;

        if (IsWindowShown && !IsSetupOpen)
        {
            SyncMachine();
            if (ShowEmptyState) FirstCurve.RefreshLive();
        }

        if (!IsWindowShown) return;

        Setup?.RefreshLive();
        ChoosePage();
    }

    /// <summary>Goes last in a sync, so that a page that shows has its contents.</summary>
    private void ChoosePage()
    {
        switch (Connection)
        {
            case ConnectionStatus.Connected:
                _lostPatience.Stop();
                Page = AppPage.Workspace;
                break;

            // Lost while in use: leave the curves up for a while, with a notice beside them, as it mostly comes back.
            case ConnectionStatus.Disconnected when Page == AppPage.Workspace:
                if (!_lostPatience.IsRunning) _lostPatience.Start();
                break;

            case ConnectionStatus.Disconnected:
                Page = AppPage.ServiceUnavailable;
                break;

            // An update is replacing the service.
            case ConnectionStatus.Connecting:
                _lostPatience.Stop();
                break;
        }
    }

    private void SyncUnassignedFans()
    {
        var unassigned = FansWhere(Fans, static fan => fan.CurveId is null, UnassignedFans);
        if (ReferenceEquals(unassigned, UnassignedFans)) return;

        SyncById(UnassignedFans, unassigned, static fan => fan.Id, static fan => fan.Id, static fan => fan, static (_, _) => { });
        HasUnassignedFans = UnassignedFans.Count > 0;
        UnassignedHeader = Strings.UnassignedHeader.With(UnassignedFans.Count);
    }

    /// <summary>
    /// Tells each fan where it sits. A label counts the other fans there, e.g. "Front 2", so one that comes or goes can
    /// change them all.
    /// </summary>
    private void RefreshPlacements()
    {
        _placementsDirty = false;
        if (Profile is not { } profile || Fans.Count == 0) return;

        var fanIds = Fans.Select(static fan => fan.Id).ToArray();
        foreach (var fan in Fans) fan.Placement = profile.PlacementOf(fan.Id, fanIds);
    }

    private void RefreshUnit()
    {
        foreach (var sensor in Sensors) sensor.RefreshUnit();
        foreach (var curve in Curves) curve.RefreshUnit();
    }

    /// <summary>The sidebar's little model and its summary: placed fans only, turning at their live speeds.</summary>
    private void SyncMachine()
    {
        if (Profile is not { } profile)
        {
            if (MachineFans.Count != 0) MachineFans = [];
            MachineSummary = Strings.NotSetUpYet;
            return;
        }

        var placed = 0;
        var changed = false;
        for (var i = 0; i < Fans.Count; i++)
        {
            var place = profile.PlaceOf(Fans[i].Id);
            if (place.Position == FanPosition.None) continue;

            changed = changed || placed == MachineFans.Count || MachineFans[placed].IsOutdated(Fans[i], place, isSelected: false);
            placed++;
        }

        if (changed || placed != MachineFans.Count)
        {
            var next = placed == 0 ? [] : new Controls.ModelFan[placed];
            for (int i = 0, slot = 0; slot < placed; i++)
            {
                var fan = Fans[i];
                var place = profile.PlaceOf(fan.Id);
                if (place.Position != FanPosition.None) next[slot++] = new(fan.Id, place.Position, place.Slot, fan.Rpm, false);
            }

            MachineFans = next;
        }

        MachineSummary = Fans.Count == 0 && !IsConnected ? Strings.WaitingForService : Machines.PlacedSummary(placed, Fans.Count);
    }

    [RelayCommand]
    private Task RetryAsync() => Service.RefreshAsync();

    /// <summary>
    /// The fans that match, in order: <paramref name="shown"/> itself while it holds just those, so that a refresh which
    /// changes nothing allocates and notifies nothing.
    /// </summary>
    internal static IReadOnlyList<FanViewModel> FansWhere(ObservableCollection<FanViewModel> fans, Func<FanViewModel, bool> matches, IReadOnlyList<FanViewModel> shown)
    {
        var count = 0;
        var same = true;
        for (var i = 0; i < fans.Count; i++)
        {
            var fan = fans[i];
            if (!matches(fan)) continue;

            same = same && count < shown.Count && ReferenceEquals(shown[count], fan);
            count++;
        }

        if (same && count == shown.Count) return shown;

        var matching = count == 0 ? [] : new FanViewModel[count];
        for (int i = 0, next = 0; next < count; i++)
        {
            if (matches(fans[i])) matching[next++] = fans[i];
        }

        return matching;
    }

    /// <summary>Updates <paramref name="target"/> in place to match <paramref name="source"/>, reusing items by id.</summary>
    /// <returns>True if items were added, removed, or reordered.</returns>
    internal static bool SyncById<TItem, TInfo>(
        ObservableCollection<TItem> target,
        IReadOnlyList<TInfo> source,
        Func<TItem, string> itemId,
        Func<TInfo, string> infoId,
        Func<TInfo, TItem> create,
        Action<TItem, TInfo> update)
    {
        // O(N) zero-allocation fast path when item count and order are unchanged (steady state).
        if (target.Count == source.Count)
        {
            var sameOrder = true;
            for (var i = 0; i < source.Count; i++)
            {
                if (!string.Equals(itemId(target[i]), infoId(source[i]), StringComparison.OrdinalIgnoreCase))
                {
                    sameOrder = false;
                    break;
                }
            }

            if (sameOrder)
            {
                for (var i = 0; i < source.Count; i++) update(target[i], source[i]);
                return false;
            }
        }

        var liveIds = source.Select(infoId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!liveIds.Contains(itemId(target[i]))) target.RemoveAt(i);
        }

        for (var i = 0; i < source.Count; i++)
        {
            var id = infoId(source[i]);
            var existing = -1;
            for (var j = 0; j < target.Count; j++)
            {
                if (string.Equals(itemId(target[j]), id, StringComparison.OrdinalIgnoreCase))
                {
                    existing = j;
                    break;
                }
            }

            if (existing < 0)
            {
                target.Insert(i, create(source[i]));
                continue;
            }

            update(target[existing], source[i]);
            if (existing != i) target.Move(existing, i);
        }

        return true;
    }
}
