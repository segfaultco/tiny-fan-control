using System;
using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace TinyFanControl.WinUI3.Services;

/// <summary>Turns the blades of one drawn fan, faster for a faster fan. For the UI thread.</summary>
/// <remarks>
/// Each frame in which something moves costs the app's compositor milliseconds of CPU, however small the thing is. So
/// blades don't turn smoothly, on every refresh of the display: every fan follows one clock that ticks
/// <see cref="StepsPerSecond"/> times a second, so that they all move in the same frames and nothing does in the others.
/// The clock runs on the compositor too, which leaves the UI thread asleep, and only while a fan turns in the active window.
/// </remarks>
/// <param name="center">What the parts turn about, in their own coordinates.</param>
/// <param name="startDegrees">Where the blades start.</param>
/// <param name="parts">The blades, and what turns with them.</param>
internal sealed class FanSpin(Vector3 center, float startDegrees, params UIElement[] parts)
{
    private const int StepsPerSecond = 20;

    /// <summary>When the clock starts over. Every fan has made whole turns by then, as its pace has two decimals.</summary>
    private const int ClockSeconds = 600;

    /// <summary>
    /// On-screen turns per second for each RPM. Real speeds (10 to 40 turns a second) would strobe, so the blades turn
    /// at a slowed, readable pace that keeps fans' speeds in proportion.
    /// </summary>
    private const double TurnsPerSecondPerRpm = 1 / 1500d;

    private const double MinTurnsPerSecond = 0.15;
    private const double MaxTurnsPerSecond = 2;

    private const string RotationProperty = "RotationAngleInDegrees";
    private const string SecondsProperty = "Seconds";
    private const string StartProperty = "Start";
    private const string PaceProperty = "Pace";

    /// <summary>The clock's time, as only the compositor can read the clock itself.</summary>
    private static readonly Stopwatch ClockTime = new();

    private static CompositionPropertySet? _clock;
    private static AnimationController? _ticking;
    private static int _running;
    private static bool _windowActive;

    /// <summary>Where the blades would be at the clock's zero, in turns, and how many they make a second.</summary>
    private double _start = startDegrees / 360;
    private double _pace;
    private CompositionPropertySet? _spin;

    /// <summary>Holds every fan where it is while the window isn't the active one.</summary>
    public static void SetWindowActive(bool active)
    {
        if (_windowActive == active) return;
        _windowActive = active;
        if (_ticking is null) return;

        if (active)
        {
            _ticking.Resume();
            ClockTime.Start();
        }
        else
        {
            _ticking.Pause();
            ClockTime.Stop();
        }
    }

    /// <summary>Starts the blades, or changes their pace from where they are. Stops them at 0 RPM.</summary>
    public void Turn(double rpm)
    {
        if (rpm <= 0)
        {
            Stop();
            return;
        }

        var pace = Math.Round(Math.Clamp(rpm * TurnsPerSecondPerRpm, MinTurnsPerSecond, MaxTurnsPerSecond), 2);
        if (_spin is { } spin)
        {
            if (pace == _pace) return;

            // Moved by what the new pace would have made of the time so far, so the blades don't jump.
            var seconds = ClockTime.Elapsed.TotalSeconds % ClockSeconds;
            _start = (_start + (seconds * (_pace - pace))) % 1;
            _pace = pace;
            spin.InsertScalar(StartProperty, (float)_start);
            spin.InsertScalar(PaceProperty, (float)pace);
            return;
        }

        var compositor = ElementCompositionPreview.GetElementVisual(parts[0]).Compositor;
        if (_running++ == 0) StartClock(compositor);

        _pace = pace;
        _spin = compositor.CreatePropertySet();
        _spin.InsertScalar(StartProperty, (float)_start);
        _spin.InsertScalar(PaceProperty, (float)pace);

        var angle = compositor.CreateExpressionAnimation($"Mod(spin.{StartProperty} + (clock.{SecondsProperty} * spin.{PaceProperty}), 1) * 360");
        angle.SetReferenceParameter("spin", _spin);
        angle.SetReferenceParameter("clock", _clock);
        foreach (var part in parts)
        {
            var visual = ElementCompositionPreview.GetElementVisual(part);
            visual.CenterPoint = center;
            visual.StartAnimation(RotationProperty, angle);
        }
    }

    public void Stop()
    {
        if (_spin is null) return;

        foreach (var part in parts) ElementCompositionPreview.GetElementVisual(part).StopAnimation(RotationProperty);
        _spin = null;

        // Even a clock that nothing follows keeps the compositor busy.
        if (--_running > 0) return;
        _clock!.StopAnimation(SecondsProperty);
        _ticking = null;
    }

    private static void StartClock(Compositor compositor)
    {
        if (_clock is null)
        {
            _clock = compositor.CreatePropertySet();
            _clock.InsertScalar(SecondsProperty, 0);
        }

        var tick = compositor.CreateScalarKeyFrameAnimation();
        tick.InsertKeyFrame(0, 0);
        tick.InsertKeyFrame(1, ClockSeconds, compositor.CreateStepEasingFunction(ClockSeconds * StepsPerSecond));
        tick.Duration = TimeSpan.FromSeconds(ClockSeconds);
        tick.IterationBehavior = AnimationIterationBehavior.Forever;
        _clock.StartAnimation(SecondsProperty, tick);
        _ticking = _clock.TryGetAnimationController(SecondsProperty);
        ClockTime.Restart();
        if (_windowActive) return;

        _ticking.Pause();
        ClockTime.Stop();
    }
}
