using System;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

/// <summary>Tray flyout: a read-only glance at every curve. Editing happens in the main window.</summary>
public sealed partial class TrayFlyoutView : UserControl
{
    public TrayFlyoutView(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    /// <summary>Asks to open the main window, with the id of the curve to show, or null to keep the selection.</summary>
    public event EventHandler<string?>? OpenRequested;

    public event EventHandler? ExitRequested;

    public MainViewModel ViewModel { get; }

    private void OnCurveClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CurveViewModel curve) OpenRequested?.Invoke(this, curve.Id);
    }

    private void OnUpdateClicked(object sender, RoutedEventArgs e)
    {
        // The window's notice has what it takes to install it, and may have been closed.
        ViewModel.Updates.Recall();
        OpenRequested?.Invoke(this, null);
    }

    private void OnOpenClicked(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, null);

    private void OnExitClicked(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);
}
