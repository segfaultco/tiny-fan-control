using System;
using System.Collections.Generic;
using System.Linq;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FanControl.WinUI3.Controls;

/// <summary>Content of the tray icon flyout: per-fan cards plus daemon status.</summary>
public sealed partial class TrayFlyoutView : UserControl
{
    private readonly FanControlService _service = FanControlService.Instance;
    private readonly Dictionary<string, FanFlyoutCard> _cards = new(StringComparer.Ordinal);
    private bool _subscribed;

    public TrayFlyoutView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event EventHandler? OpenMainWindowRequested;

    public event EventHandler? ExitRequested;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            _service.Changed += OnServiceChanged;
            _subscribed = true;
        }

        Render(_service.State);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed) return;
        _service.Changed -= OnServiceChanged;
        _subscribed = false;
    }

    private void OnServiceChanged() => DispatcherQueue.TryEnqueue(() => Render(_service.State));

    private void Render(ControlState state)
    {
        StatusLineText.Text = HardwareFormat.StatusLine(state.Source);
        StatusDetailText.Text = state.Detail ?? "Waiting for status…";
        ToolTipService.SetToolTip(StatusDetailText, state.Detail);
        StatusDot.Fill = StatusBrush(state.Source);

        var connecting = state.Fans.Count == 0 && state.Source == DataSourceKind.Checking;
        ConnectingPanel.Visibility = connecting ? Visibility.Visible : Visibility.Collapsed;
        ConnectingRing.IsActive = connecting;
        NoFansText.Visibility = state.Fans.Count == 0 && !connecting ? Visibility.Visible : Visibility.Collapsed;

        RenderCards(state);
    }

    private void RenderCards(ControlState state)
    {
        var liveIds = state.Fans.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in _cards.Keys.Where(id => !liveIds.Contains(id)).ToArray())
        {
            var card = _cards[stale];
            card.Expanding -= OnCardExpanding;
            FansPanel.Children.Remove(card);
            _cards.Remove(stale);
        }

        for (var i = 0; i < state.Fans.Count; i++)
        {
            var fan = state.Fans[i];
            if (!_cards.TryGetValue(fan.Id, out var card))
            {
                card = new FanFlyoutCard();
                card.Expanding += OnCardExpanding;
                _cards[fan.Id] = card;
            }

            card.Update(fan, state.Sensors);

            var currentIndex = FansPanel.Children.IndexOf(card);
            if (currentIndex == i) continue;
            if (currentIndex >= 0) FansPanel.Children.RemoveAt(currentIndex);
            FansPanel.Children.Insert(i, card);
        }
    }

    private void OnCardExpanding(object? sender, EventArgs e)
    {
        foreach (var card in _cards.Values)
        {
            if (!ReferenceEquals(card, sender)) card.IsExpanded = false;
        }
    }

    private static Brush StatusBrush(DataSourceKind source)
    {
        var key = source switch
        {
            DataSourceKind.Daemon => "SystemFillColorSuccessBrush",
            DataSourceKind.Mock => "SystemFillColorCautionBrush",
            _ => "SystemFillColorNeutralBrush",
        };

        return Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Colors.Gray);
    }

    private void OnOpenMainWindowClicked(object sender, RoutedEventArgs e) =>
        OpenMainWindowRequested?.Invoke(this, EventArgs.Empty);

    private void OnRefreshClicked(object sender, RoutedEventArgs e) => _ = _service.RefreshAsync();

    private void OnExitClicked(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);
}
