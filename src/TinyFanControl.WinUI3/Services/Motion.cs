using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;
using WinRT;

namespace TinyFanControl.WinUI3.Services;

/// <summary>The app's own animations. All of them stay off when "Animation effects" is off in Windows settings.</summary>
internal static class Motion
{
    /// <summary>How far below its place a page starts when it takes over the window, in DIPs.</summary>
    public const float PageRise = 8;

    private static readonly UISettings Settings = new();

    public static bool IsEnabled => Settings.AnimationsEnabled;

    /// <summary>Whether the main window can be seen on screen; continuous Composition animations pause while false.</summary>
    public static bool IsWindowShown { get; private set; } = true;

    /// <summary>Raised on the UI thread when window visibility or a major visual section's visibility changes.</summary>
    public static event Action? ActivityChanged;

    public static void SetWindowShown(bool shown)
    {
        if (IsWindowShown == shown) return;
        IsWindowShown = shown;
        ActivityChanged?.Invoke();
    }

    /// <summary>Tells continuous animations to recheck whether an ancestor collapsed or reappeared.</summary>
    public static void NotifyVisibilityChanged() => ActivityChanged?.Invoke();

    /// <summary>Whether <paramref name="element"/> and every visual ancestor above it are visible (not Collapsed).</summary>
    [DynamicWindowsRuntimeCast(typeof(UIElement))]
    public static bool IsEffectivelyVisible(UIElement element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement ui && ui.Visibility == Visibility.Collapsed) return false;
        }

        return true;
    }

    /// <summary>
    /// For x:Bind, which has no &amp;&amp;: whether a progress ring in the main window spins, or a bar there runs
    /// indeterminate. Both redraw every frame even while the window is hidden or minimized.
    /// </summary>
    public static bool WhileShown(bool busy, bool windowShown) => busy && windowShown;

    /// <summary>Ease-out with a long tail: quick to answer, gentle to settle.</summary>
    public static CompositionEasingFunction EaseOut(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1), new Vector2(0.3f, 1));

    /// <summary>Fills or empties a wizard's step bar; when animated, the fill grows from the left or shrinks back.</summary>
    public static void FillBar(UIElement fill, bool done, bool animate)
    {
        var visual = ElementCompositionPreview.GetElementVisual(fill);
        var target = done ? 1f : 0f;
        visual.StopAnimation("Scale.X");

        if (!animate || !IsEnabled)
        {
            visual.Scale = new Vector3(target, 1, 1);
            return;
        }

        var compositor = visual.Compositor;
        var grow = compositor.CreateScalarKeyFrameAnimation();
        grow.InsertKeyFrame(0, 1 - target);
        grow.InsertKeyFrame(1, target, EaseOut(compositor));
        grow.Duration = TimeSpan.FromMilliseconds(360);
        visual.StartAnimation("Scale.X", grow);
    }

    /// <summary>
    /// Makes <paramref name="element"/> rise into place every time it becomes visible. It leaves at once: an implicit
    /// hide animation would keep not just the element but whatever page is closing around it on screen, at full
    /// opacity, over the page that replaces it.
    /// </summary>
    public static void AttachRise(UIElement element)
    {
        if (!IsEnabled) return;

        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        ElementCompositionPreview.SetImplicitShowAnimation(element, Rise(ElementCompositionPreview.GetElementVisual(element).Compositor, 4));
    }

    /// <summary>Makes <paramref name="element"/> rise into place once, from <paramref name="distance"/> below.</summary>
    public static void RiseIn(UIElement element, float distance = 4)
    {
        if (!IsEnabled) return;

        var visual = ElementCompositionPreview.GetElementVisual(element);
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        visual.StartAnimationGroup(Rise(visual.Compositor, distance));
    }

    private static CompositionAnimationGroup Rise(Compositor compositor, float distance)
    {
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, EaseOut(compositor));
        fade.Duration = TimeSpan.FromMilliseconds(250);

        var rise = compositor.CreateVector3KeyFrameAnimation();
        rise.Target = "Translation";
        rise.InsertKeyFrame(0, new Vector3(0, distance, 0));
        rise.InsertKeyFrame(1, Vector3.Zero, EaseOut(compositor));
        rise.Duration = TimeSpan.FromMilliseconds(250);

        var group = compositor.CreateAnimationGroup();
        group.Add(fade);
        group.Add(rise);
        return group;
    }
}
