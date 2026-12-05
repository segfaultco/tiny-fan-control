using System.Collections.Generic;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

public sealed partial class HardwareTreeView : UserControl
{
    public HardwareTreeView()
    {
        InitializeComponent();
        BuildTree();
    }

    private void BuildTree()
    {
        var state = FanControlService.Instance.State;

        HardwareTree.RootNodes.Clear();
        HardwareTree.RootNodes.Add(CreateSectionNode("Fans", HardwareFormat.Fans(state)));
        HardwareTree.RootNodes.Add(CreateSectionNode("Sensors", HardwareFormat.Sensors(state)));
    }

    private static TreeViewNode CreateSectionNode(string title, IReadOnlyList<HardwareItem> items)
    {
        var sectionNode = new TreeViewNode
        {
            Content = CreateSectionHeader(title),
            IsExpanded = true
        };

        foreach (var item in items)
        {
            sectionNode.Children.Add(new TreeViewNode { Content = CreateDeviceRow(item) });
        }

        return sectionNode;
    }

    private static TextBlock CreateSectionHeader(string title)
    {
        return new TextBlock
        {
            Text = title,
            Style = Application.Current.Resources["BodyStrongTextBlockStyle"] as Style
        };
    }

    private static Grid CreateDeviceRow(HardwareItem device)
    {
        var row = new Grid
        {
            ColumnSpacing = 8,
            Margin = new Thickness(0, 2, 0, 2)
        };

        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock
        {
            Text = device.Name,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var summaryText = new TextBlock
        {
            Text = device.Summary,
            Opacity = 0.72,
            Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style
        };

        Grid.SetColumn(summaryText, 1);
        row.Children.Add(nameText);
        row.Children.Add(summaryText);

        return row;
    }
}
