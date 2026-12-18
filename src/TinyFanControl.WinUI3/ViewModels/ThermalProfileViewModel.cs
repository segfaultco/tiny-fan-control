using CommunityToolkit.Mvvm.ComponentModel;
using TinyFanControl.Ipc;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>One thermal profile of the firmware, as the profile picker lists it.</summary>
public sealed partial class ThermalProfileViewModel : ObservableObject
{
    public ThermalProfileViewModel(CurrentSnapshotMessage.ThermalProfileDto info)
    {
        Id = info.Id;
        Update(info);
    }

    public string Id { get; }

    [ObservableProperty]
    public partial string Name { get; private set; } = "";

    /// <summary>True for the profile the firmware runs now. Choosing it again asks the service for nothing.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => Name;

    internal void Update(CurrentSnapshotMessage.ThermalProfileDto info)
    {
        Name = info.Name;
        IsActive = info.IsActive;
    }
}
