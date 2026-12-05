using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using Microsoft.UI.Dispatching;

namespace FanControl.WinUI3.ViewModels;

/// <summary>
/// App-wide view state shared by the main window and the tray flyout. Lives as long as the app, so the
/// selection and unsaved drafts survive closing and reopening the window.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly DispatcherQueue _dispatcher;

    /// <remarks>Must be created on the UI thread.</remarks>
    public MainViewModel(FanControlService service)
    {
        Service = service;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        service.Changed += () => _dispatcher.TryEnqueue(Sync);
        Sync();
    }

    public FanControlService Service { get; }

    public ObservableCollection<FanViewModel> Fans { get; } = [];

    public ObservableCollection<SensorViewModel> Sensors { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(IsDisconnected), nameof(ConnectionText))]
    public partial ConnectionStatus Connection { get; set; }

    [ObservableProperty]
    public partial string? ConnectionError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial FanViewModel? SelectedFan { get; set; }

    public bool HasSelection => SelectedFan is not null;

    public bool IsConnected => Connection == ConnectionStatus.Connected;

    public bool IsDisconnected => Connection == ConnectionStatus.Disconnected;

    /// <summary>Still waiting for the first answer, with nothing to show yet.</summary>
    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    public partial bool HasNoFans { get; private set; }

    public string ConnectionText => Connection switch
    {
        ConnectionStatus.Connected => "Connected",
        ConnectionStatus.Disconnected => "Service unavailable",
        _ => "Connecting…",
    };

    public SensorViewModel? FindSensor(string? id) =>
        id is null ? null : Sensors.FirstOrDefault(sensor => string.Equals(sensor.Id, id, StringComparison.Ordinal));

    public void SelectFan(string fanId) =>
        SelectedFan = Fans.FirstOrDefault(fan => string.Equals(fan.Id, fanId, StringComparison.Ordinal)) ?? SelectedFan;

    /// <summary>Pulls the service's latest state into the view models. UI thread only.</summary>
    public void Sync()
    {
        var state = Service.State;
        Connection = state.Connection;
        ConnectionError = state.Error;

        if (state.Connection == ConnectionStatus.Connected)
        {
            // Sensors first: new fans pick their default sensor from this list.
            SyncSensors(state.Sensors);
            SyncFans(state.Fans); // Updates each fan's live values too.
        }
        else
        {
            if (state.Connection == ConnectionStatus.Disconnected)
            {
                // Keep the fans (and any drafts) but stop showing readings that are no longer live.
                foreach (var sensor in Sensors) sensor.TemperatureC = null;
                foreach (var fan in Fans) fan.MarkStale();
            }

            foreach (var fan in Fans) fan.RefreshLive();
        }

        if (SelectedFan is null || !Fans.Contains(SelectedFan))
        {
            SelectedFan = Fans.FirstOrDefault();
        }

        IsLoading = Connection == ConnectionStatus.Connecting && Fans.Count == 0;
        HasNoFans = IsConnected && Fans.Count == 0;
    }

    [RelayCommand]
    private Task RetryAsync() => Service.RefreshAsync();

    private void SyncSensors(IReadOnlyList<SensorInfo> sensors)
    {
        SyncById(
            Sensors,
            sensors,
            sensor => sensor.Id,
            info => info.Id,
            info => new SensorViewModel(info),
            (sensor, info) => sensor.Update(info));
    }

    private void SyncFans(IReadOnlyList<FanInfo> fans)
    {
        SyncById(
            Fans,
            fans,
            fan => fan.Id,
            info => info.Id,
            info => new FanViewModel(this, info),
            (fan, info) => fan.Update(info));
    }

    /// <summary>Updates <paramref name="target"/> in place to match <paramref name="source"/>, reusing items by id.</summary>
    private static void SyncById<TItem, TInfo>(
        ObservableCollection<TItem> target,
        IReadOnlyList<TInfo> source,
        Func<TItem, string> itemId,
        Func<TInfo, string> infoId,
        Func<TInfo, TItem> create,
        Action<TItem, TInfo> update)
    {
        var liveIds = source.Select(infoId).ToHashSet(StringComparer.Ordinal);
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
                if (string.Equals(itemId(target[j]), id, StringComparison.Ordinal))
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
    }
}
