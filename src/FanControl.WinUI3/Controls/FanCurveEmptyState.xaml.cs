using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

public sealed partial class FanCurveEmptyState : UserControl
{
    public FanCurveEmptyState()
    {
        InitializeComponent();
    }

    private void DefineFanCurveClicked(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        FanCurveEditorWindow.Show();
    }
}
