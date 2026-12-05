using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;

namespace FanControl.WinUI3.Services;

/// <summary>
/// Debug builds only (calls compile away elsewhere): renders the main window to a PNG and exits, for UI review
/// without a visible desktop.
/// Combine with <c>--demo</c>. Environment variables:
/// <list type="bullet">
/// <item><c>FANCONTROL_SNAPSHOT</c>: output path (required).</item>
/// <item><c>FANCONTROL_SNAPSHOT_THEME</c>: Light or Dark.</item>
/// <item><c>FANCONTROL_SNAPSHOT_SIZE</c>: window size in DIPs, e.g. 1000x680.</item>
/// <item><c>FANCONTROL_SNAPSHOT_FAN</c>: index of the fan to select.</item>
/// <item><c>FANCONTROL_SNAPSHOT_EDIT</c>: 1 to select a curve point and nudge it, leaving unsaved changes.</item>
/// </list>
/// </summary>
internal static class DebugSnapshot
{
    private static string? OutputPath => Environment.GetEnvironmentVariable("FANCONTROL_SNAPSHOT");

    /// <summary>Must run in the App constructor: the app theme can't change later.</summary>
    [Conditional("DEBUG")]
    public static void ApplyTheme(Application app)
    {
        if (!string.IsNullOrWhiteSpace(OutputPath) &&
            Enum.TryParse<ApplicationTheme>(Environment.GetEnvironmentVariable("FANCONTROL_SNAPSHOT_THEME"), true, out var theme))
        {
            app.RequestedTheme = theme;
        }
    }

    [Conditional("DEBUG")]
    public static async void TryRun(MainWindow window)
    {
        var path = OutputPath;
        if (string.IsNullOrWhiteSpace(path) || window.Content is not Panel root) return;

        try
        {
            // Let the demo data arrive and the window get its DPI.
            await Task.Delay(1500);

            if (Environment.GetEnvironmentVariable("FANCONTROL_SNAPSHOT_SIZE")?.Split('x') is [var w, var h] &&
                int.TryParse(w, out var width) && int.TryParse(h, out var height))
            {
                var scale = root.XamlRoot?.RasterizationScale ?? 1;
                window.AppWindow.ResizeClient(new SizeInt32((int)(width * scale), (int)(height * scale)));
            }

            var viewModel = window.ViewModel;
            if (int.TryParse(Environment.GetEnvironmentVariable("FANCONTROL_SNAPSHOT_FAN"), out var fanIndex) &&
                fanIndex >= 0 && fanIndex < viewModel.Fans.Count)
            {
                viewModel.SelectedFan = viewModel.Fans[fanIndex];
            }

            if (Environment.GetEnvironmentVariable("FANCONTROL_SNAPSHOT_EDIT") == "1" &&
                viewModel.SelectedFan is { Points.Count: > 2 } fan)
            {
                var point = fan.Points[2];
                fan.SelectedPoint = point;
                fan.MovePoint(point, point.TemperatureC, point.Percentage + 8);
            }

            // Mica isn't part of the XAML tree, so stand in for it with the matching solid fill.
            root.Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"];
            await Task.Delay(1000);

            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(root);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await using var file = File.Create(path);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, file.AsRandomAccessStream());
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth,
                (uint)bitmap.PixelHeight,
                96,
                96,
                pixels);
            await encoder.FlushAsync();
        }
        finally
        {
            App.Instance?.ExitApplication();
        }
    }
}
