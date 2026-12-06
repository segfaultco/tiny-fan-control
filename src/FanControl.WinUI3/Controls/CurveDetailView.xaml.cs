using System;
using System.Linq;
using FanControl.Ipc;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace FanControl.WinUI3.Controls;

/// <summary>Shows a fan's mode-change warning only while there is an error to show.</summary>
public sealed class ErrorVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is string { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

/// <summary>Readings, fans and curve editor for one fan curve.</summary>
public sealed partial class CurveDetailView : UserControl
{
    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(
        nameof(Curve),
        typeof(CurveViewModel),
        typeof(CurveDetailView),
        new PropertyMetadata(null, (d, _) => ((CurveDetailView)d).OnCurveChanged()));

    public CurveDetailView()
    {
        InitializeComponent();
        OnCurveChanged();
        Motion.AttachFade(AppliedNote);
    }

    public CurveViewModel? Curve
    {
        get => (CurveViewModel?)GetValue(CurveProperty);
        set => SetValue(CurveProperty, value);
    }

    // Instance method: x:Bind function bindings on the control's own members can't call statics.
    public string PresetButtonName(string presetName) => $"Preset: {presetName}";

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
    private void OnFanOptionsOpening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target is not FrameworkElement { DataContext: FanViewModel fan }) return;

        menu.Items.Clear();
        menu.Items.Add(fan.IsAuto
            ? new MenuFlyoutItem { Text = "Follow this curve", Command = fan.SetModeCommand, CommandParameter = FanModeDto.Curve }
            : new MenuFlyoutItem { Text = "Leave to firmware (Auto)", Command = fan.SetModeCommand, CommandParameter = FanModeDto.Auto });
        menu.Items.Add(new MenuFlyoutSeparator());

        var remove = new MenuFlyoutItem { Text = "Remove from this curve", DataContext = fan };
        remove.Click += OnRemoveFanClicked;
        menu.Items.Add(remove);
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
            curve.ErrorMessage = FanControlService.Describe(ex);
        }
    }
}
