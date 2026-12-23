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
        var sync = Crash.Guard(Sync);
        service.Changed += () =>
        {
            if (Interlocked.Exchange(ref _syncQueued, 1) == 0)
            {
                dispatcher.TryEnqueue(sync);
            }
        };
        Sync();
    }

    private readonly MachineProfileStore _profiles;
    private Task _savingProfile = Task.CompletedTask;
    private int _syncQueued;
    private bool _isTrayFlyoutOpen;
    private bool _isHardwareFlyoutOpen;
    private bool _placementsDirty = true;
    private MachineProfile? _placementsProfile;
    private int _lastUnassignedCount = -1;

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
        get => _isTrayFlyoutOpen;
        set
        {
            if (_isTrayFlyoutOpen == value) return;
            _isTrayFlyoutOpen = value;
            if (value) RefreshTrayLanes();
        }
    }

    /// <summary>Whether the hardware flyout in the sidebar is currently open.</summary>
    public bool IsHardwareFlyoutOpen
    {
        get => _isHardwareFlyoutOpen;
        set
        {
            if (_isHardwareFlyoutOpen == value) return;
            _isHardwareFlyoutOpen = value;
            if (value) RefreshHardware();
        }
    }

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(IsDisconnected), nameof(ConnectionText))]
    public partial ConnectionStatus Connection { get; set; }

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
        if (value is CurveViewModel curve && IsWindowShown && !IsSetupOpen) curve.RefreshChartIfNeeded();
    }

    [ObservableProperty]
    public partial bool HasNoFans { get; private set; }

    [ObservableProperty]
    public partial bool HasUnassignedFans { get; private set; }

    [ObservableProperty]
    public partial string UnassignedHeader { get; private set; } = "";

    public string ConnectionText => Connection switch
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

    /// <summary>Creates a curve on the service and selects it. Throws when the service rejects it.</summary>
    public async Task CreateCurveAsync(FanCurve curve)
    {
        var id = Guid.NewGuid().ToString();
        await Service.SaveCurveAsync(id, curve);
        Sync();

        if (FindCurve(id) is { } created)
        {
            created.RequestReveal();
            SelectedItem = created;
        }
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
        ConnectionError = state.Error;

        // When neither the main window nor the tray flyout is open (e.g. background update download), skip all visual sync.
        if (!IsWindowShown && !IsTrayFlyoutOpen)
        {
            return;
        }

        if (IsHardwareFlyoutOpen || connectionChanged) Hardware.Sync(state);

        var fansChanged = false;
        if (state.Connection == ConnectionStatus.Connected)
        {
            // Sensors and fans first: curves look both up by id.
            SyncById(Sensors, state.Sensors, static sensor => sensor.Id, static info => info.Id, static info => new SensorViewModel(info), static (sensor, info) => sensor.Update(info));
            fansChanged = SyncById(Fans, state.Fans, static fan => fan.Id, static info => info.Id, info => new FanViewModel(this, info), static (fan, info) => fan.Update(info));
            SyncById(Curves, state.Curves, static curve => curve.Id, static info => info.Id, info => new CurveViewModel(this, info), static (curve, info) => curve.Update(info));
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

        if (_placementsDirty || fansChanged || !ReferenceEquals(_placementsProfile, Profile))
        {
            RefreshFanPlacements();
        }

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
        HasUnassignedFans = UnassignedFans.Count > 0;
        if (_lastUnassignedCount != UnassignedFans.Count)
        {
            _lastUnassignedCount = UnassignedFans.Count;
            UnassignedHeader = Strings.UnassignedHeader.With(_lastUnassignedCount);
        }

        if (IsWindowShown && !IsSetupOpen)
        {
            SyncMachine();
            if (ShowEmptyState) FirstCurve.RefreshLive();
        }

        if (IsWindowShown) Setup?.RefreshLive();
    }

    private void SyncUnassignedFans()
    {
        var count = 0;
        for (var i = 0; i < Fans.Count; i++)
        {
            if (Fans[i].CurveId is null) count++;
        }

        if (count == UnassignedFans.Count)
        {
            var same = true;
            var u = 0;
            for (var i = 0; i < Fans.Count; i++)
            {
                if (Fans[i].CurveId is not null) continue;
                if (!ReferenceEquals(UnassignedFans[u++], Fans[i]))
                {
                    same = false;
                    break;
                }
            }

            if (same) return;
        }

        var unassigned = new FanViewModel[count];
        var index = 0;
        for (var i = 0; i < Fans.Count; i++)
        {
            if (Fans[i].CurveId is null) unassigned[index++] = Fans[i];
        }

        SyncById(UnassignedFans, unassigned, static fan => fan.Id, static fan => fan.Id, static fan => fan, static (_, _) => { });
    }

    private void RefreshFanPlacements()
    {
        _placementsDirty = false;
        _placementsProfile = Profile;

        if (Profile is not { } profile || Fans.Count == 0)
        {
            for (var i = 0; i < Fans.Count; i++) Fans[i].UpdatePlacement(null);
            return;
        }

        // Single O(F) pass: count placed fans per position, then assign labels without O(F^2) rescans.
        var counts = new Dictionary<FanPosition, int>();
        var fanIds = new string[Fans.Count];
        for (var i = 0; i < Fans.Count; i++)
        {
            var id = Fans[i].Id;
            fanIds[i] = id;
            var pos = profile.PlaceOf(id).Position;
            if (pos != FanPosition.None) counts[pos] = counts.GetValueOrDefault(pos) + 1;
        }

        for (var i = 0; i < Fans.Count; i++)
        {
            var place = profile.PlaceOf(fanIds[i]);
            string? label = null;
            if (place.Position != FanPosition.None)
            {
                label = counts[place.Position] == 1
                    ? Machines.Label(place.Position)
                    : profile.PlacementOf(fanIds[i], fanIds);
            }

            Fans[i].UpdatePlacement(label);
        }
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

        var placedCount = 0;
        for (var i = 0; i < Fans.Count; i++)
        {
            if (profile.PlaceOf(Fans[i].Id).Position != FanPosition.None) placedCount++;
        }

        var changed = placedCount != MachineFans.Count;
        if (!changed)
        {
            var slot = 0;
            for (var i = 0; i < Fans.Count; i++)
            {
                var fan = Fans[i];
                var place = profile.PlaceOf(fan.Id);
                if (place.Position == FanPosition.None) continue;

                var existing = MachineFans[slot++];
                if (existing.Position != place.Position ||
                    existing.Slot != place.Slot ||
                    !string.Equals(existing.Id, fan.Id, StringComparison.Ordinal) ||
                    (existing.Rpm > 0) != (fan.Rpm > 0) ||
                    Math.Abs(existing.Rpm - fan.Rpm) >= 15)
                {
                    changed = true;
                    break;
                }
            }
        }

        if (changed)
        {
            var placed = placedCount == 0 ? [] : new Controls.ModelFan[placedCount];
            var slot = 0;
            for (var i = 0; i < Fans.Count; i++)
            {
                var fan = Fans[i];
                var place = profile.PlaceOf(fan.Id);
                if (place.Position != FanPosition.None)
                {
                    placed[slot++] = new Controls.ModelFan(fan.Id, place.Position, place.Slot, fan.Rpm, false);
                }
            }

            MachineFans = placed;
        }

        MachineSummary = Fans.Count == 0 && !IsConnected ? Strings.WaitingForService : Machines.PlacedSummary(placedCount, Fans.Count);
    }

    [RelayCommand]
    private Task RetryAsync() => Service.RefreshAsync();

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
