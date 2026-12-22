using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.ViewModels;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>A fan that no curve drives: its readings, and ways to put it on a curve.</summary>
public sealed partial class FanDetailView : UserControl
{
    public static readonly DependencyProperty FanProperty = DependencyProperty.Register(
        nameof(Fan),
        typeof(FanViewModel),
        typeof(FanDetailView),
        new PropertyMetadata(null, (d, _) => ((FanDetailView)d).OnFanChanged()));

    public FanDetailView()
    {
        InitializeComponent();
        OnFanChanged();
    }

    /// <summary>Asks to start the new-curve wizard with this fan already picked.</summary>
    public event EventHandler<FanViewModel>? NewCurveRequested;

    public FanViewModel? Fan
    {
        get => (FanViewModel?)GetValue(FanProperty);
        set => SetValue(FanProperty, value);
    }

    private void OnFanChanged() => Root.Visibility = Fan is null ? Visibility.Collapsed : Visibility.Visible;

    private void OnNewCurveClicked(object sender, RoutedEventArgs e)
    {
        if (Fan is { } fan) NewCurveRequested?.Invoke(this, fan);
    }

    /// <summary>Adding goes into the curve's draft and opens it, so the change is applied like any other edit.</summary>
    private void OnCurvesMenuOpening(object? sender, object e)
    {
        CurvesMenu.Items.Clear();
        if (Fan is not { } fan || App.Instance?.ViewModel is not { } owner) return;

        foreach (var curve in owner.Curves)
        {
            var item = new MenuFlyoutItem { Text = curve.Name };
            ToolTipService.SetToolTip(item, curve.Summary);
            item.Click += (_, _) =>
            {
                curve.AddFan(fan);
                owner.SelectedItem = curve;
            };
            CurvesMenu.Items.Add(item);
        }

        if (owner.Curves.Count == 0)
        {
            CurvesMenu.Items.Add(new MenuFlyoutItem { Text = Strings.NoCurvesYet, IsEnabled = false });
        }
    }
}
