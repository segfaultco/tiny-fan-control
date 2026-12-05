using System;
using FanControl.WinUI3.Services;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Xaml.Controls;
using WinUIEx;

namespace FanControl.WinUI3;

/// <summary>Fan list on the left, the selected fan's readings and curve on the right.</summary>
public sealed partial class MainWindow : WindowEx
{
    private readonly IDisposable _polling;

    public MainWindow(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppIcon.Attach(this);

        // Keep readings fresh while the window exists; closing it returns the app to tray-only idle.
        _polling = viewModel.Service.BeginPolling();
        Closed += (_, _) => _polling.Dispose();

        DebugSnapshot.TryRun(this);
    }

    public MainViewModel ViewModel { get; }

    // x:Bind can't two-way bind SelectedItem (object) to a typed property, so selection flows back here.
    private void OnFanSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FanList.SelectedItem is FanViewModel fan) ViewModel.SelectedFan = fan;
    }
}
