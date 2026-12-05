using System.Collections.Generic;
using FanControl.WinUI3;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

public sealed partial class HardwareSidebar : UserControl
{
    public IReadOnlyList<MockHardwareDevice> Fans { get; } = MockHardwareCatalog.Fans;

    public IReadOnlyList<MockHardwareDevice> Sensors { get; } = MockHardwareCatalog.Sensors;

    public HardwareSidebar()
    {
        InitializeComponent();
    }
}
