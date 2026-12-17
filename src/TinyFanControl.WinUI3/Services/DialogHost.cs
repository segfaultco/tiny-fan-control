using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// Serializes <see cref="ContentDialog"/> launches per <see cref="XamlRoot"/>. WinUI throws if two dialogs open on
/// the same root at once, and dialogs can be opened from both the main window and child views.
/// </summary>
internal static class DialogHost
{
    private static readonly HashSet<XamlRoot> OpenRoots = [];

    /// <returns>What the user chose; <see cref="ContentDialogResult.None"/> when a dialog is already open.</returns>
    public static async Task<ContentDialogResult> ShowAsync(XamlRoot? root, Func<ContentDialog> create)
    {
        if (root is null || !OpenRoots.Add(root)) return ContentDialogResult.None;

        try
        {
            var dialog = create();
            dialog.XamlRoot = root;
            return await dialog.ShowAsync();
        }
        finally
        {
            OpenRoots.Remove(root);
        }
    }
}
