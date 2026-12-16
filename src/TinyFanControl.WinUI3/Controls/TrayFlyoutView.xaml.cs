using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.WinUI3.ViewModels;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>
/// Tray flyout: a read-only glance at every curve, its sensor and its fans over the last 30 s. Editing happens in the
/// main window, which a curve opens.
/// </summary>
public sealed partial class TrayFlyoutView : UserControl
{
    public TrayFlyoutView(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        viewModel.RefreshTrayLanes();
        Unloaded += (_, _) => Bindings.StopTracking();
    }

    /// <summary>Asks to open the main window, with the id of the curve to show, or null to keep the selection.</summary>
    public event EventHandler<string?>? OpenRequested;

    public event EventHandler? ExitRequested;

    public MainViewModel ViewModel { get; }

    private void OnCurveClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CurveViewModel curve) OpenRequested?.Invoke(this, curve.Id);
    }

    private void OnOpenClicked(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, null);

    private void OnExitClicked(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);
}
