using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using TinyFanControl.WinUI3.ViewModels;
using WinRT;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>Readings, fans and curve editor for one fan curve.</summary>
public sealed partial class CurveDetailView : UserControl
{
    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(
        nameof(Curve),
        typeof(CurveViewModel),
        typeof(CurveDetailView),
        new PropertyMetadata(null, (d, _) => ((CurveDetailView)d).OnCurveChanged()));

    /// <summary>Whether the window is wide enough for the selected point's label.</summary>
    public static readonly DependencyProperty HasRoomProperty = DependencyProperty.Register(
        nameof(HasRoom),
        typeof(bool),
        typeof(CurveDetailView),
        new PropertyMetadata(true));

    /// <summary>How wide the hysteresis meter is; 0 when there is no room for it. Its number box stays.</summary>
    public static readonly DependencyProperty MeterWidthProperty = DependencyProperty.Register(
        nameof(MeterWidth),
        typeof(double),
        typeof(CurveDetailView),
        new PropertyMetadata(0.0));

    public CurveDetailView()
    {
        InitializeComponent();
        OnCurveChanged();
        Motion.AttachRise(AppliedNote);
    }

    public CurveViewModel? Curve
    {
        get => (CurveViewModel?)GetValue(CurveProperty);
        set => SetValue(CurveProperty, value);
    }

    public bool HasRoom
    {
        get => (bool)GetValue(HasRoomProperty);
        private set => SetValue(HasRoomProperty, value);
    }

    public double MeterWidth
    {
        get => (double)GetValue(MeterWidthProperty);
        private set => SetValue(MeterWidthProperty, value);
    }

    // Instance methods: x:Bind function bindings on the control's own members can't call statics.
    public string PresetButtonName(string presetName) => $"Preset: {presetName}";

    public Visibility SummaryVisibility(bool isDirty, bool justApplied) => isDirty || justApplied ? Visibility.Collapsed : Visibility.Visible;

    public Visibility MeterVisibility(double width, bool usesHysteresis) => width > 0 && usesHysteresis ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// What the settings row holds besides the sensor box and the meter: the two number boxes, the space left of each of
    /// them and of the meter, and the page's padding.
    /// </summary>
    private const double SettingsWidth = 280;

    /// <summary>Narrower than this, the selected point's boxes have no room for their label.</summary>
    private const double RoomyWidth = 704;

    private void OnScrollerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // At least the window's height, so the chart takes what the rest leaves.
        Root.MinHeight = e.NewSize.Height;
        HasRoom = e.NewSize.Width >= RoomyWidth;
        // The meter is the only place to drag the hysteresis, so it takes its room first; the sensor box keeps its least.
        MeterWidth = HysteresisMeter.FitWidth(e.NewSize.Width - SettingsWidth - SensorBox.MinWidth);
    }

    private void OnCurveChanged() => Root.Visibility = Curve is null ? Visibility.Collapsed : Visibility.Visible;

    // x:Bind can't two-way bind SelectedItem (object) to a typed property, so selection flows back here.
    // Nulls are ignored: they come from the lists resetting, not from the user.
    private void OnSensorSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Curve is { } curve && SensorBox.SelectedItem is SensorViewModel sensor) curve.SelectedSensor = sensor;
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (Curve is { } curve) curve.ErrorMessage = null;
    }

    /// <summary>Lists the presets with the one the curve matches checked.</summary>
    private void OnPresetsMenuOpening(object? sender, object e)
    {
        PresetsMenu.Items.Clear();
        if (Curve is not { } curve) return;

        foreach (var preset in CurvePresets.All)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = preset.Name,
                GroupName = "Presets",
                IsChecked = preset.Name == curve.PresetName,
            };
            ToolTipService.SetToolTip(item, preset.Description);
            item.Click += (_, _) => curve.ApplyPreset(preset);
            PresetsMenu.Items.Add(item);
        }

        if (curve.PresetName == CurvePresets.CustomName)
        {
            PresetsMenu.Items.Add(new MenuFlyoutSeparator());
            PresetsMenu.Items.Add(new RadioMenuFlyoutItem
            {
                Text = "Custom (edited)",
                GroupName = "Presets",
                IsChecked = true,
                IsEnabled = false,
            });
        }
    }

    private void OnOverlayHelpOpening(object? sender, object e)
    {
        if (Curve?.ExplainOverlay() is var (reason, when)) (OverlayReason.Text, OverlayWhen.Text) = (reason, when);
    }

    /// <summary>Offers every controllable fan not on this curve; fans on another curve say where they come from.</summary>
    private void OnAddFanMenuOpening(object? sender, object e)
    {
        AddFanMenu.Items.Clear();
        if (Curve is not { } curve) return;

        var owner = App.Instance?.ViewModel;
        var available = curve.AvailableFans().OrderBy(fan => fan.CurveId is not null).ToArray();
        foreach (var fan in available)
        {
            var from = fan.CurveId is { } curveId && owner?.FindCurve(curveId) is { } other ? $"  ·  now on {other.Name}" : "";
            var item = new MenuFlyoutItem { Text = $"{fan.ShortName}  ·  {fan.LocationText}{from}" };
            ToolTipService.SetToolTip(item, fan.Name);
            item.Click += (_, _) => curve.AddFan(fan);
            AddFanMenu.Items.Add(item);
        }

        if (available.Length == 0)
        {
            AddFanMenu.Items.Add(new MenuFlyoutItem { Text = "Every controllable fan is already here", IsEnabled = false });
        }
    }

    /// <summary>Built on open, so the menu always offers the mode the fan isn't in now.</summary>
    [DynamicWindowsRuntimeCast(typeof(MenuFlyout))]
    private void OnFanOptionsOpening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target is not FrameworkElement { Tag: FanViewModel fan }) return;

        menu.Items.Clear();
        menu.Items.Add(fan.IsAuto
            ? new MenuFlyoutItem { Text = "Follow this curve", Command = fan.SetModeCommand, CommandParameter = FanModeDto.Curve }
            : new MenuFlyoutItem { Text = "Leave to firmware (Auto)", Command = fan.SetModeCommand, CommandParameter = FanModeDto.Auto });
        menu.Items.Add(new MenuFlyoutSeparator());

        var remove = new MenuFlyoutItem { Text = "Remove from this curve", DataContext = fan };
        remove.Click += OnRemoveFanClicked;
        menu.Items.Add(remove);
    }

    private void OnLeaveToFirmwareClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FanViewModel fan }) fan.SetModeCommand.Execute(FanModeDto.Auto);
    }

    private void OnRemoveFanClicked(object sender, RoutedEventArgs e)
    {
        if (Curve is { } curve && sender is FrameworkElement { DataContext: FanViewModel fan }) curve.RemoveFan(fan);
    }

    private async void OnRenameClicked(object sender, RoutedEventArgs e)
    {
        if (Curve is not { } curve) return;

        var box = new TextBox
        {
            Text = curve.Name,
            MaxLength = FanCurve.MaxNameLength,
            Header = "Name",
            SelectionStart = 0,
            SelectionLength = curve.Name.Length,
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Rename curve",
            Content = box,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(box.Text);
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);

        if (await dialog.ShowAsync() == ContentDialogResult.Primary) curve.Rename(box.Text);
    }

    private async void OnDeleteClicked(object sender, RoutedEventArgs e)
    {
        if (Curve is not { } curve || App.Instance?.ViewModel is not { } owner) return;

        var fans = curve.Fans.Count switch
        {
            0 => "It drives no fans.",
            1 => "Its fan stops following a curve and goes back to its firmware (Auto).",
            var count => $"Its {count} fans stop following a curve and go back to their firmware (Auto).",
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = $"Delete “{curve.Name}”?",
            Content = new TextBlock { Text = fans, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            await owner.DeleteCurveAsync(curve);
        }
        catch (Exception ex)
        {
            curve.ErrorMessage = ex.Message;
        }
    }
}
