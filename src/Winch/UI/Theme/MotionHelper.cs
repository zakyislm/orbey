using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Winch.Core.Win32;

namespace Winch.UI.Theme;

/// <summary>
/// Crisp Apple-style pop-in, fade-out, content cross-slide, and tactile Orb press animations.
/// Animates Window.Opacity to 0 before Hide() so WS_EX_LAYERED never flashes stale bitmaps on re-open.
/// </summary>
public static class MotionHelper
{
    public static void PrepareModalPopIn(Window window, UIElement target)
    {
        window.Tag = "open";
        LiquidGlassHelper.SetExcludeFromCapture(window, false);
        if (target is FrameworkElement fe)
        {
            fe.RenderTransformOrigin = new Point(0.5, 0.5);
        }

        var group = EnsurePopInTransform(target);
        var scale = (ScaleTransform)group.Children[0];
        var slide = (TranslateTransform)group.Children[1];

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        slide.BeginAnimation(TranslateTransform.YProperty, null);
        window.BeginAnimation(UIElement.OpacityProperty, null);
        target.BeginAnimation(UIElement.OpacityProperty, null);

        target.Opacity = 1.0;
        window.Opacity = 0.0;
        scale.ScaleX = 0.94;
        scale.ScaleY = 0.94;
        slide.Y = 6;
    }

    public static void PlayModalPopIn(Window window, UIElement target)
    {
        var group = EnsurePopInTransform(target);
        var scale = (ScaleTransform)group.Children[0];
        var slide = (TranslateTransform)group.Children[1];

        window.Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (!window.IsVisible || !Equals(window.Tag, "open")) return;

            var decel = new QuarticEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(200);

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1.0, dur) { EasingFunction = decel });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1.0, dur) { EasingFunction = decel });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, dur) { EasingFunction = decel });
            window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = decel });
        });
    }

    public static void HideSmooth(Window window, UIElement target, Action? onHidden = null)
    {
        if (!window.IsVisible || Equals(window.Tag, "closing"))
        {
            onHidden?.Invoke();
            return;
        }

        window.Tag = "closing";
        LiquidGlassHelper.SetExcludeFromCapture(window, true);
        var group = EnsurePopInTransform(target);
        var scale = (ScaleTransform)group.Children[0];
        var slide = (TranslateTransform)group.Children[1];

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(150);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, dur) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, dur) { EasingFunction = ease });
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, dur) { EasingFunction = ease });

        var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(135)) { EasingFunction = ease };
        fadeOut.Completed += (_, _) =>
        {
            if (Equals(window.Tag, "closing"))
            {
                window.Hide();
                LiquidGlassHelper.SetExcludeFromCapture(window, false);
                onHidden?.Invoke();
            }
        };
        window.BeginAnimation(UIElement.OpacityProperty, fadeOut);
    }

    public static void PlayContentFadeSlide(UIElement target)
    {
        var slide = new TranslateTransform(0, 6);
        target.RenderTransform = slide;
        target.Opacity = 0.35;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(165);

        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, dur) { EasingFunction = ease });
        target.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.35, 1.0, dur) { EasingFunction = ease });
    }

    public static void AnimateOrbScale(UIElement target, double toScale, int ms)
    {
        if (target is FrameworkElement fe)
        {
            fe.RenderTransformOrigin = new Point(0.5, 0.5);
        }

        if (target.RenderTransform is not ScaleTransform scale)
        {
            scale = new ScaleTransform(1.0, 1.0);
            target.RenderTransform = scale;
        }

        IEasingFunction ease = toScale >= 1.0
            ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(ms);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(toScale, dur) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(toScale, dur) { EasingFunction = ease });
    }

    private static TransformGroup EnsurePopInTransform(UIElement target)
    {
        if (target.RenderTransform is TransformGroup existing
            && existing.Children.Count == 2
            && existing.Children[0] is ScaleTransform
            && existing.Children[1] is TranslateTransform)
        {
            return existing;
        }

        var group = new TransformGroup();
        group.Children.Add(new ScaleTransform(1, 1));
        group.Children.Add(new TranslateTransform(0, 0));
        target.RenderTransform = group;
        return group;
    }
}
