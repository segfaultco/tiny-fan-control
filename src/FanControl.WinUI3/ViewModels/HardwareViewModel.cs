using System.Collections.ObjectModel;

namespace FanControl.WinUI3.ViewModels;

/// <summary>
/// The Hardware page: every backend the service knows. It holds only what the service reports, so it has no drafts.
/// The main view model keeps one instance and selects it the way it selects a curve or a fan.
/// </summary>
public sealed class HardwareViewModel
{
    public ObservableCollection<BackendViewModel> Backends { get; } = [];
}
