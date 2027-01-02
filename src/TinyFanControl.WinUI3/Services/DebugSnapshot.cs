using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Controls;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.ViewModels;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using WinRT;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// Debug builds only (calls compile away elsewhere): renders the main window to a PNG and exits, for UI review
/// without a visible desktop.
/// Combine with <c>--demo</c>, or <c>--demo-laptop</c> for the step that finds fan controls. Environment variables:
/// <list type="bullet">
/// <item><c>TINYFANCONTROL_SNAPSHOT</c>: output path (required).</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_THEME</c>: Light or Dark.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_SIZE</c>: window size in DIPs, e.g. 1000x680.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_CURVE</c>: index of the curve to select.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_FAN</c>: index of the unassigned fan to select.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_HARDWARE</c>: 1 to render the machine flyout.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_SETTINGS</c>: 1 to render the Settings dialog instead, open before OVERRIDE and UNIT change.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_SCROLL</c>: how far down to scroll an open dialog, in DIPs, or End.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_FEEDBACK</c>: 1 to render the feedback flyout instead.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_OVERRIDE</c>: Light or Dark, as picked in Settings against THEME, which is Windows'.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_UNIT</c>: Celsius or Fahrenheit.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_EDIT</c>: 1 to select a curve point and nudge it, leaving unsaved changes.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_POINTS</c>: points to give the selected curve, in °C and percent, e.g. 40:20,90:5.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_APPLIED</c>: 1, with EDIT, to apply that change and show its confirmation.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_FANS</c>: how many fans to put on the selected curve, 0 for none.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_HYSTERESIS</c>: °C of hysteresis to give the selected curve; with APPLIED, applied.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_DELAY</c>: ms to let the demo temperatures drift before the picture.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_REVEAL</c>: 0 to 1, how far into a new curve's reveal to show the selected curve.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_TRAY</c>: 1 to render the tray flyout instead.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_NONE</c>: 1 to clear the selection, as on a first run.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_WIZARD</c>: 1, 2 or 3 to render the new-curve wizard at that step instead.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_SETUP</c>: 1 to 3 to open the machine setup at that step of the machine's: the demo laptop has three.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_MACHINE</c>: Tower, SmallFormFactor, MiniPc, Laptop or Handheld, the machine the setup starts on.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_FIRSTRUN</c>: 1, with SETUP, to start as if nothing were saved yet.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_PLACED</c>: with SETUP, how many fans to place before the picture, or where to place them in turn, e.g. Top,Front 3.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_FIND</c>: with SETUP at 2, how many seconds to spin up the fan being placed before the picture.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_UPDATE</c>: UpToDate, CheckError, Available, Confirm, Downloading, Error or Updated, for a demo with an updater; Confirm is the question before the install. Without a snapshot, for a demo to click through.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_DISCOVERY</c>: with <c>--demo-laptop</c> and SETUP, the state to show the step that finds fan controls in:
/// idle, discovering, ready, empty, testing, passed, failed, handedback, error; consent for ready with the test's dialog open;
/// accepted to accept the passed control, which moves on to the fans.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_EVIDENCE</c>: 1, with DISCOVERY, to open the first candidate's evidence.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_HEADERS</c>: with SETUP at the fans step (2 on the tower), the state to show the check of the fans
/// that read 0 RPM in: checking, second (the second fan's turn), done or cancelled. Without it the check starts by itself,
/// as it does for real, but stays at its first answer: a snapshot's window doesn't count as shown, so nothing polls the demo.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_NOCURVES</c>: 1 to start the tower demo with no curves, as on a first run. Also without a snapshot.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_SERVICE</c>: a <see cref="ServiceProblem"/>, e.g. Stopped, for a demo whose service can't be
/// reached. Also without a snapshot, for a demo to click through: starting the service makes it answer.</item>
/// <item><c>TINYFANCONTROL_SNAPSHOT_SERVICE_ACTION</c>: with SERVICE, a <see cref="ServiceActivity"/> or
/// <see cref="ServiceActionResult"/> to show, e.g. Restarting or Declined.</item>
/// </list>
/// </summary>
internal static class DebugSnapshot
{
    private static string? OutputPath => Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT");

    /// <summary>True in a Debug build asked to take a snapshot; Release builds never are.</summary>
#if DEBUG
    public static bool IsRequested => !string.IsNullOrWhiteSpace(OutputPath);
#else
    public static bool IsRequested => false;
#endif

    /// <summary>The updater for <c>TINYFANCONTROL_SNAPSHOT_UPDATE</c>, or null for none, as with every service without one.</summary>
    public static UpdateStatusDto? Update
    {
        get
        {
#if DEBUG
            var idle = new UpdateStatusDto(UpdatePhaseDto.Idle, "1.2.0", null, 0, true, DateTimeOffset.Now, null, null, false);
            var available = idle with { AvailableVersion = "1.3.0" };
            return Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_UPDATE")?.ToLowerInvariant() switch
            {
                "uptodate" => idle,
                "checkerror" => idle with { LastChecked = null, CheckError = "No such host is known. (github.com:443)" },
                "available" or "confirm" => available,
                "downloading" => available with { Phase = UpdatePhaseDto.Downloading, Percent = 10 },
                "error" => available with { InstallError = "Windows Installer couldn't install version 1.3.0 (error 1603)." },
                "updated" => idle with { CurrentVersion = "1.3.0", JustUpdated = true },
                _ => null,
            };
#else
            return null;
#endif
        }
    }

    /// <summary>What is wrong with the demo's service, for <c>TINYFANCONTROL_SNAPSHOT_SERVICE</c>, or null when it answers.</summary>
#if DEBUG
    public static ServiceProblem? Service =>
        Enum.TryParse<ServiceProblem>(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_SERVICE"), true, out var problem) ? problem : null;
#else
    public static ServiceProblem? Service => null;
#endif

    /// <summary>Whether the demo starts with no curves, for <c>TINYFANCONTROL_SNAPSHOT_NOCURVES</c>.</summary>
#if DEBUG
    public static bool NoCurves => Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_NOCURVES") == "1";
#else
    public static bool NoCurves => false;
#endif

    /// <summary>Must run in the App constructor: the app theme can't change later.</summary>
    [Conditional("DEBUG")]
    public static void ApplyTheme(Application app)
    {
        if (!string.IsNullOrWhiteSpace(OutputPath) &&
            Enum.TryParse<ApplicationTheme>(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_THEME"), true, out var theme))
        {
            app.RequestedTheme = theme;
        }
    }

    [Conditional("DEBUG")]
    [DynamicWindowsRuntimeCast(typeof(Panel))]
    [DynamicWindowsRuntimeCast(typeof(ContentDialog))]
    public static async void TryRun(MainWindow window)
    {
        var path = OutputPath;
        if (string.IsNullOrWhiteSpace(path) || window.Content is not Panel root) return;

        try
        {
            // Let the demo data arrive and the window get its DPI.
            await Task.Delay(1500);

            if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_SIZE")?.Split('x') is [var w, var h] &&
                int.TryParse(w, out var width) && int.TryParse(h, out var height))
            {
                var scale = root.XamlRoot?.RasterizationScale ?? 1;
                window.AppWindow.ResizeClient(new SizeInt32((int)(width * scale), (int)(height * scale)));
            }

            var viewModel = window.ViewModel;
            if (int.TryParse(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_CURVE"), out var curveIndex) &&
                curveIndex >= 0 && curveIndex < viewModel.Curves.Count)
            {
                viewModel.SelectedItem = viewModel.Curves[curveIndex];
            }

            if (int.TryParse(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_FAN"), out var fanIndex) &&
                fanIndex >= 0 && fanIndex < viewModel.UnassignedFans.Count)
            {
                viewModel.SelectedItem = viewModel.UnassignedFans[fanIndex];
            }

            if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_SETTINGS") == "1")
            {
                _ = window.ShowSettingsAsync();
                await Task.Delay(500);
            }

            if (Enum.TryParse<ElementTheme>(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_OVERRIDE"), true, out var theme)) viewModel.Settings.Theme = theme;

            if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_NONE") == "1") viewModel.SelectedItem = null;

            if (int.TryParse(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_SETUP"), out var setupStep) && setupStep is >= 1 and <= 3)
            {
                var discovery = Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_DISCOVERY")?.ToLowerInvariant();
                if (discovery is { Length: > 0 } && viewModel.Service.Client is DemoDaemonClient demo)
                {
                    demo.DebugSetDiscovery(discovery);
                    await viewModel.Service.RefreshAsync();
                }

                if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_HEADERS") is { Length: > 0 } headers && viewModel.Service.Client is DemoDaemonClient checking)
                {
                    checking.DebugSetHeaderCheck(headers);
                    await viewModel.Service.RefreshAsync();
                }

                var kind = Machines.ParseKind(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_MACHINE"));
                var firstRun = Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_FIRSTRUN") == "1";
                viewModel.DebugOpenSetup(firstRun, kind);
                await Task.Delay(300);
                if (viewModel.Setup is { } setup)
                {
                    setup.Page = setup.Pages[Math.Min(setupStep, setup.Pages.Count) - 1];
                    if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_PLACED") is { Length: > 0 } places)
                    {
                        // Place the first fans the way someone working down the list would.
                        FanPosition[] order = kind switch
                        {
                            MachineKind.Tower => [FanPosition.CpuCooler, FanPosition.Front, FanPosition.Front, FanPosition.Rear, FanPosition.Top],
                            MachineKind.SmallFormFactor => [FanPosition.CpuCooler, FanPosition.Front, FanPosition.Top, FanPosition.Top, FanPosition.Bottom],
                            MachineKind.MiniPc => [FanPosition.Top, FanPosition.Bottom],
                            _ => [FanPosition.Left, FanPosition.Right, FanPosition.Center],
                        };
                        var picks = int.TryParse(places, out var placed)
                            ? order.Take(placed).Select(position => new FanPlace(position, 0))
                            : places.Split(',').Select(MachineProfileStore.ParsePlace);
                        foreach (var place in picks.Take(setup.Fans.Count)) setup.PlaceSelected(place);
                    }

                    if (int.TryParse(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_FIND"), out var seconds))
                    {
                        if (setup.SelectedFan is { } fan) setup.ToggleSpinUp(fan);
                        await Task.Delay(TimeSpan.FromSeconds(seconds));
                    }

                    await Task.Delay(300);
                    if (discovery == "accepted" && setup.Discovery.Test?.PassedCandidate is { } passed) await setup.Discovery.AcceptAsync(passed);

                    if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_EVIDENCE") == "1" &&
                        setup.Discovery.Candidates.FirstOrDefault() is { } candidate)
                    {
                        candidate.ShowsEvidence = true;
                    }

                    if (discovery == "consent" && FindDescendant<SetupView>(root) is { } setupView)
                    {
                        _ = setupView.DebugShowTestDialogAsync();
                        await Task.Delay(1000);
                    }
                }
            }

            if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_EDIT") == "1" &&
                viewModel.SelectedCurve is { Points.Count: > 2 } curve)
            {
                var point = curve.Points[2];
                curve.SelectedPoint = point;
                curve.MovePoint(point, point.TemperatureC, point.Percentage + 8);

                if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_APPLIED") == "1")
                {
                    await curve.ApplyCommand.ExecuteAsync(null);
                    curve.SelectedPoint = null;
                }
            }

            if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_POINTS") is { Length: > 0 } shape)
            {
                var points = shape.Split(',').Select(point => point.Split(':'))
                    .Select(point => new CurvePoint(double.Parse(point[0], CultureInfo.InvariantCulture), int.Parse(point[1], CultureInfo.InvariantCulture)))
                    .ToArray();
                viewModel.SelectedCurve?.ApplyPreset(new CurvePreset("", "", points));
            }

            if (int.TryParse(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_FANS"), out var fanCount) && viewModel.SelectedCurve is { } fanCurve)
            {
                while (fanCurve.Fans.Count > fanCount) fanCurve.RemoveFan(fanCurve.Fans[^1]);
                foreach (var fan in fanCurve.AvailableFans().Take(fanCount - fanCurve.Fans.Count).ToArray()) fanCurve.AddFan(fan);
            }

            if (double.TryParse(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_HYSTERESIS"), CultureInfo.InvariantCulture, out var hysteresis) &&
                viewModel.SelectedCurve is { } heldCurve)
            {
                heldCurve.HysteresisC = hysteresis;
                if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_APPLIED") == "1") await heldCurve.ApplyCommand.ExecuteAsync(null);
            }

            // After the edit, which an install would lose.
            if (string.Equals(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_UPDATE"), "Confirm", StringComparison.OrdinalIgnoreCase))
            {
                _ = window.InstallUpdateAsync();
                await Task.Delay(500);
            }

            // After the edit, as from the Settings dialog over it.
            if (Enum.TryParse<TemperatureUnit>(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_UNIT"), true, out var unit))
            {
                viewModel.Settings.TemperatureUnit = unit;
            }

            if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_SERVICE_ACTION") is { Length: > 0 } serviceAction)
            {
                viewModel.ServiceUnavailable.DebugSetAction(serviceAction);
            }

            if (int.TryParse(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_DELAY"), out var delay)) await Task.Delay(delay);

            // Mica isn't part of the XAML tree, so stand in for it with the matching solid fill.
            root.Background = ThemeResources.Brush(root, "SolidBackgroundFillColorBaseBrush");
            await Task.Delay(1000);

#if DEBUG
            // The reveal runs on the compositor, which a RenderTargetBitmap can't see; freeze a frame of it instead.
            if (double.TryParse(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_REVEAL"), CultureInfo.InvariantCulture, out var progress) &&
                FindDescendant<CurveChart>(root) is { } chart)
            {
                chart.DebugFreezeReveal(progress);
            }
#endif

            UIElement target = root;
            if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_HARDWARE") == "1")
            {
                target = ShowAsFlyout(root, new HardwareView { ViewModel = viewModel });
                await Task.Delay(1000);
            }

            if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_TRAY") == "1")
            {
                // The real flyout opens from the notification area.
                target = ShowAsFlyout(root, new TrayFlyoutView(viewModel));
                await Task.Delay(1000);
            }

            if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_FEEDBACK") == "1" && FindDescendant<FeedbackButton>(root) is { } feedback)
            {
                target = ShowAsFlyout(root, feedback.DebugTakeFlyout());
                await Task.Delay(1000);
            }

            if (int.TryParse(Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_WIZARD"), out var step) && step is >= 1 and <= 3)
            {
                var dialog = new NewCurveDialog(viewModel) { XamlRoot = root.XamlRoot, RequestedTheme = root.ActualTheme };
                _ = dialog.ShowAsync();
                dialog.DebugShowStep(step - 1);
                await Task.Delay(1000);
            }

            // A dialog opens in a popup outside the window's tree; render the popup's content.
            if (VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot) is [{ Child: ContentDialog open }, ..])
            {
                target = open;
                if (Environment.GetEnvironmentVariable("TINYFANCONTROL_SNAPSHOT_SCROLL") is { Length: > 0 } scroll)
                {
                    var viewer = FindScrollable(open) ?? throw new InvalidOperationException("Nothing in the dialog scrolls.");
                    var offset = double.TryParse(scroll, CultureInfo.InvariantCulture, out var dips) ? dips : viewer.ScrollableHeight;
                    viewer.ChangeView(null, offset, null, disableAnimation: true);
                    await Task.Delay(500);
                }
            }

            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(target);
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
        catch (Exception ex)
        {
            // An async void method has no caller to report to; leave the reason next to the missing picture.
            await File.WriteAllTextAsync(path + ".error.txt", ex.ToString());
        }
        finally
        {
            App.Instance?.ExitApplication();
        }
    }

    /// <summary>
    /// A flyout's presenter renders as nothing, and one outside a popup never sizes. So this frames its content the way
    /// the presenter does: its fill, stroke, corners and padding.
    /// </summary>
    private static Border ShowAsFlyout(Panel root, UIElement content)
    {
        var resources = Application.Current.Resources;
        var presenter = new Border
        {
            Child = content,
            Padding = new Thickness(16),
            Background = ThemeResources.Brush(root, "FlyoutPresenterBackground"),
            BorderBrush = ThemeResources.Brush(root, "FlyoutBorderThemeBrush"),
            BorderThickness = (Thickness)resources["FlyoutBorderThemeThickness"],
            CornerRadius = (CornerRadius)resources["OverlayCornerRadius"],
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetRowSpan(presenter, 2);
        root.Children.Add(presenter);
        return presenter;
    }

    private static ScrollViewer? FindScrollable(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer { ScrollableHeight: > 0 } viewer) return viewer;
            if (FindScrollable(child) is { } nested) return nested;
        }

        return null;
    }

    [DynamicWindowsRuntimeCast(typeof(UIElement))]
    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match && (child is not UIElement element || element.Visibility == Visibility.Visible)) return match;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }

        return null;
    }
}
