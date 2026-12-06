using System;
using System.Linq;
using System.Numerics;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Shapes;

namespace FanControl.WinUI3.Controls;

/// <summary>A starting shape as the wizard offers it: the preset, and what it would do at the current reading.</summary>
/// <param name="NowTemperatureC">The picked sensor's reading, or NaN when it has none.</param>
public sealed record PresetChoice(CurvePreset Preset, double NowTemperatureC)
{
    /// <summary>The speed the preset gives at the current reading, e.g. "40%".</summary>
    public double? NowPercentage => double.IsNaN(NowTemperatureC) ? null : CurveMath.Evaluate(Preset.Points, NowTemperatureC);

    /// <summary>Follows the preset's name: "· 40% now", or nothing without a reading.</summary>
    public string NowText => NowPercentage is { } percentage ? $"· {Format.Percent(percentage)} now" : "";
}

/// <summary>
/// Creates a curve in three steps: the sensor it follows, the fans it drives, then its name and starting shape.
/// Finishing sends the curve to the service, so its fans start following it right away.
/// </summary>
public sealed partial class NewCurveDialog : ContentDialog
{
    private static readonly (string Caption, string Title, string Help)[] Steps =
    [
        ("Sensor", "What should the fans follow?", "Pick the temperature that decides how fast they spin."),
        ("Fans", "Which fans should it drive?", "A fan follows one curve at a time. Picking one that follows another curve moves it here."),
        ("Shape", "Name it and pick a starting shape", "You can fine-tune every point on the chart afterwards."),
    ];

    private static readonly int LastStep = Steps.Length - 1;

    private readonly MainViewModel _owner;
    private int _step;

    /// <summary>The last name the wizard suggested; once the box holds anything else, the user's name is kept.</summary>
    private string _suggestedName = "";

    /// <param name="fan">A fan to have picked already, when the wizard starts from that fan.</param>
    public NewCurveDialog(MainViewModel owner, FanViewModel? fan = null)
    {
        _owner = owner;
        InitializeComponent();
        NameBox.MaxLength = FanCurve.MaxNameLength;

        SensorList.ItemsSource = owner.Sensors;

        // Fans no curve drives yet are the likely picks, so they come first.
        var controllable = owner.Fans
            .Where(candidate => candidate.IsControllable)
            .OrderBy(candidate => candidate.CurveId is not null)
            .ToArray();
        FanList.ItemsSource = controllable;

        var monitorOnly = owner.Fans.Count - controllable.Length;
        MonitorOnlyNote.Text = controllable.Length == 0
            ? "None of the fans the service reports can be controlled."
            : monitorOnly switch
            {
                0 => "",
                1 => "1 more fan can only be monitored, so it isn't listed.",
                _ => $"{monitorOnly} more fans can only be monitored, so they aren't listed.",
            };
        MonitorOnlyNote.Visibility = MonitorOnlyNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        ShowPresets(CurvePresets.Default);

        if (fan is not null)
        {
            // A graphics card's fan most likely wants to follow that card.
            SensorList.SelectedItem = owner.Sensors.FirstOrDefault(sensor =>
                fan.Icon == DeviceIconKind.Gpu && sensor.Icon == DeviceIconKind.Gpu && sensor.HardwareName == fan.HardwareName);
            if (controllable.Contains(fan)) FanList.SelectedItems.Add(fan);
        }

        ShowStep(0);
    }

    /// <summary>Debug snapshots only: jumps to a step with the first sensor and two fans picked.</summary>
    internal void DebugShowStep(int step)
    {
        if (SensorList.SelectedItem is null && _owner.Sensors.Count > 0) SensorList.SelectedIndex = 0;
        if (FanList.SelectedItems.Count == 0 && FanList.ItemsSource is FanViewModel[] { Length: > 1 } fans)
        {
            FanList.SelectedItems.Add(fans[^1]);
            FanList.SelectedItems.Add(fans[^2]);
        }

        ShowStep(step);
    }

    private SensorViewModel? SelectedSensor => SensorList.SelectedItem as SensorViewModel;

    private CurvePreset SelectedPreset => (PresetChoices.SelectedItem as PresetChoice)?.Preset ?? CurvePresets.Default;

    private void ShowStep(int step)
    {
        var previous = _step;
        _step = step;
        var (caption, title, help) = Steps[step];

        StepCaption.Text = $"Step {step + 1} of {Steps.Length} · {caption}";
        StepTitle.Text = title;
        StepHelp.Text = help;

        Rectangle[] fills = [StepFill1, StepFill2, StepFill3];
        for (var i = 0; i < fills.Length; i++) FillStep(fills[i], i <= step, animate: i <= Math.Max(step, previous) && i > Math.Min(step, previous));

        SensorList.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
        FansStep.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        ShapeStep.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;

        PrimaryButtonText = step == LastStep ? "Create curve" : "Next";
        SecondaryButtonText = step == 0 ? "" : "Back";

        if (step == LastStep)
        {
            SuggestName();
            ShowPresets(SelectedPreset);
            UpdateSummary();
        }

        ErrorBar.IsOpen = false;
        UpdatePrimaryButton();
    }

    private void UpdatePrimaryButton() => IsPrimaryButtonEnabled = _step switch
    {
        0 => SelectedSensor is not null,
        1 => FanList.SelectedItems.Count > 0,
        _ => !string.IsNullOrWhiteSpace(NameBox.Text),
    };

    /// <summary>Names the curve after its sensor, unless the user typed a name of their own.</summary>
    private void SuggestName()
    {
        if (NameBox.Text != _suggestedName) return;

        _suggestedName = _owner.UniqueCurveName(SelectedSensor?.KindLabel ?? "Curve");
        NameBox.Text = _suggestedName;
    }

    /// <summary>Lists the presets against the picked sensor's reading, keeping <paramref name="selected"/> picked.</summary>
    private void ShowPresets(CurvePreset selected)
    {
        var now = SelectedSensor?.TemperatureC is { } temperature ? temperature : double.NaN;
        var choices = CurvePresets.All.Select(preset => new PresetChoice(preset, now)).ToArray();
        PresetChoices.ItemsSource = choices;
        PresetChoices.SelectedItem = choices.First(choice => choice.Preset == selected);
    }

    /// <summary>Says what creating the curve does right now: which fans, from which reading, at what speed.</summary>
    private void UpdateSummary()
    {
        var fans = Format.Count(FanList.SelectedItems.Count, "fan");
        var choice = PresetChoices.SelectedItem as PresetChoice;
        Summary.Text = SelectedSensor switch
        {
            null => "",
            { TemperatureC: null } sensor => $"Drives {fans} from {sensor.ShortName} on {sensor.HardwareName}.",
            var sensor => $"{sensor.ShortName} reads {sensor.TemperatureText} now, so {SelectedPreset.Name} will run {fans} at {Format.Percent(choice?.NowPercentage)}.",
        };
    }

    /// <summary>Fills or empties one step's bar; when animated, the fill grows from the left or shrinks back.</summary>
    private static void FillStep(Rectangle fill, bool done, bool animate)
    {
        var visual = ElementCompositionPreview.GetElementVisual(fill);
        var target = done ? 1f : 0f;
        visual.StopAnimation("Scale.X");

        if (!animate || !Motion.IsEnabled)
        {
            visual.Scale = new Vector3(target, 1, 1);
            return;
        }

        var compositor = visual.Compositor;
        var grow = compositor.CreateScalarKeyFrameAnimation();
        grow.InsertKeyFrame(0, 1 - target);
        grow.InsertKeyFrame(1, target, Motion.EaseOut(compositor));
        grow.Duration = TimeSpan.FromMilliseconds(360);
        visual.StartAnimation("Scale.X", grow);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePrimaryButton();

    private void OnPresetSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_step == LastStep) UpdateSummary();
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e) => UpdatePrimaryButton();

    private void OnSecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_step > 0) ShowStep(_step - 1);
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_step < LastStep)
        {
            args.Cancel = true;
            ShowStep(_step + 1);
            return;
        }

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var curve = new FanCurve(
                NameBox.Text.Trim(),
                SelectedSensor!.Id,
                FanList.SelectedItems.OfType<FanViewModel>().Select(fan => fan.Id).ToArray(),
                SelectedPreset.Points,
                FanCurve.DefaultHysteresisC,
                FanCurve.DefaultProbeIntervalMs);

            await _owner.CreateCurveAsync(curve);
        }
        catch (Exception ex)
        {
            ErrorBar.Message = FanControlService.Describe(ex);
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
        finally
        {
            UpdatePrimaryButton();
            deferral.Complete();
        }
    }
}
