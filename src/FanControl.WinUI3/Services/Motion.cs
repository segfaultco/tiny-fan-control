using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace FanControl.WinUI3.Services;

/// <summary>The app's own animations. All of them stay off when "Animation effects" is off in Windows settings.</summary>
internal static class Motion
{
    private static readonly UISettings Settings = new();

    public static bool IsEnabled => Settings.AnimationsEnabled;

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
    /// Makes <paramref name="element"/> rise into place as it becomes visible and fade as it collapses. The
    /// collapse frees its layout space at once; only the picture lingers while it fades.
    /// </summary>
    public static void AttachFade(UIElement element)
    {
        if (!IsEnabled) return;

        var compositor = ElementCompositionPreview.GetElementVisual(element).Compositor;

        var fadeIn = compositor.CreateScalarKeyFrameAnimation();
        fadeIn.Target = "Opacity";
        fadeIn.InsertKeyFrame(0, 0);
        fadeIn.InsertKeyFrame(1, 1, EaseOut(compositor));
        fadeIn.Duration = TimeSpan.FromMilliseconds(250);

        var rise = compositor.CreateVector3KeyFrameAnimation();
        rise.Target = "Translation";
        rise.InsertKeyFrame(0, new Vector3(0, 4, 0));
        rise.InsertKeyFrame(1, Vector3.Zero, EaseOut(compositor));
        rise.Duration = TimeSpan.FromMilliseconds(250);

        var show = compositor.CreateAnimationGroup();
        show.Add(fadeIn);
        show.Add(rise);

        var hide = compositor.CreateScalarKeyFrameAnimation();
        hide.Target = "Opacity";
        hide.InsertKeyFrame(0, 1);
        hide.InsertKeyFrame(1, 0);
        hide.Duration = TimeSpan.FromMilliseconds(400);

        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        ElementCompositionPreview.SetImplicitShowAnimation(element, show);
        ElementCompositionPreview.SetImplicitHideAnimation(element, hide);
    }
}
