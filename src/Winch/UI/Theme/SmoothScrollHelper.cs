using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Winch.UI.Theme;

/// <summary>
/// Frame-rate-independent VSync smooth scrolling for every WPF ScrollViewer.
/// Driven directly by CompositionTarget.Rendering + Stopwatch delta-time so scrolling stays
/// silky-smooth at 60/120/144/240Hz even when Windows system animation/motion effects are turned off,
/// with zero idle CPU usage when at rest.
/// </summary>
public static class SmoothScrollHelper
{
    private const double PixelsPerStandardNotch = 84.0;
    private const double DecayRate = 13.5; // Reaches 95% in ~220ms regardless of monitor Hz
    private const double SettleEpsilon = 0.35;

    private sealed class SmoothState
    {
        public double CurrentOffset;
        public double TargetOffset;
        public bool Animating;
        public long LastTimestamp;
        public EventHandler? RenderHandler;
    }

    private static readonly ConditionalWeakTable<ScrollViewer, SmoothState> States = new();

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(SmoothScrollHelper),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv) return;

        if ((bool)e.NewValue)
        {
            sv.PreviewMouseWheel += OnPreviewMouseWheel;
            sv.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            sv.PreviewKeyDown += OnPreviewKeyDown;
            sv.Unloaded += OnUnloaded;
            sv.IsVisibleChanged += OnIsVisibleChanged;
        }
        else
        {
            sv.PreviewMouseWheel -= OnPreviewMouseWheel;
            sv.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
            sv.PreviewKeyDown -= OnPreviewKeyDown;
            sv.Unloaded -= OnUnloaded;
            sv.IsVisibleChanged -= OnIsVisibleChanged;
            StopAnimation(sv);
        }
    }

    /// <summary>
    /// Feeds a mouse wheel delta into the ScrollViewer's smooth inertia engine.
    /// Returns true if the ScrollViewer consumed the wheel delta (false if already at edge so parent can scroll).
    /// </summary>
    public static bool WheelScroll(ScrollViewer sv, int delta)
    {
        if (delta == 0 || sv.ScrollableHeight <= 0.5) return false;

        var state = States.GetOrCreateValue(sv);
        if (!state.Animating)
        {
            state.CurrentOffset = sv.VerticalOffset;
            state.TargetOffset = sv.VerticalOffset;
        }

        // Scale smoothly for both standard mouse wheels (+/-120) and fine precision touchpads
        double step = -(delta / 120.0) * PixelsPerStandardNotch;
        double clampedTarget = Math.Clamp(state.TargetOffset + step, 0.0, sv.ScrollableHeight);

        // If already pinned at top or bottom edge in the requested direction, let parent ScrollViewer handle it
        if (Math.Abs(clampedTarget - state.TargetOffset) < 0.1 &&
            Math.Abs(clampedTarget - sv.VerticalOffset) < 0.5)
        {
            return false;
        }

        state.TargetOffset = clampedTarget;
        StartAnimation(sv, state);
        return true;
    }

    /// <summary>
    /// Smoothly glides the ScrollViewer to a specific vertical offset (e.g. category quick-jump).
    /// </summary>
    public static void ScrollToSmooth(ScrollViewer sv, double targetOffset)
    {
        var state = States.GetOrCreateValue(sv);
        if (!state.Animating)
        {
            state.CurrentOffset = sv.VerticalOffset;
        }
        state.TargetOffset = Math.Clamp(targetOffset, 0.0, Math.Max(0.0, sv.ScrollableHeight));
        StartAnimation(sv, state);
    }

    /// <summary>
    /// Smoothly glides the ScrollViewer so the target element stays comfortably visible
    /// between optional sticky top/bottom chrome insets (used by keyboard navigation).
    /// </summary>
    public static void EnsureVisible(ScrollViewer sv, FrameworkElement target, double topPadding = 12.0, double bottomPadding = 12.0)
    {
        if (sv.ScrollableHeight <= 0.5 || !sv.IsLoaded || !target.IsLoaded) return;
        if (sv.Content is not UIElement contentRoot) return;

        try
        {
            var pt = target.TranslatePoint(new Point(0, 0), contentRoot);
            double itemTop = pt.Y;
            double itemBottom = pt.Y + target.ActualHeight;
            double viewTop = sv.VerticalOffset;
            double viewBottom = viewTop + sv.ViewportHeight;

            if (itemTop < viewTop + topPadding)
            {
                ScrollToSmooth(sv, Math.Max(0.0, itemTop - topPadding));
            }
            else if (itemBottom > viewBottom - bottomPadding)
            {
                ScrollToSmooth(sv, Math.Min(sv.ScrollableHeight, itemBottom - sv.ViewportHeight + bottomPadding));
            }
        }
        catch { }
    }

    /// <summary>
    /// Cancels any active momentum and jumps immediately to the given offset (e.g. tab switch reset).
    /// </summary>
    public static void SnapTo(ScrollViewer sv, double offset)
    {
        StopAnimation(sv);
        double clamped = Math.Clamp(offset, 0.0, Math.Max(0.0, sv.ScrollableHeight));
        if (States.TryGetValue(sv, out var state))
        {
            state.CurrentOffset = clamped;
            state.TargetOffset = clamped;
        }
        sv.ScrollToVerticalOffset(clamped);
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv || e.Handled) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;

        // If pointer is inside a nested child ScrollViewer that can still scroll in this direction, let it go first
        if (e.OriginalSource is DependencyObject src && HasScrollableChildInDirection(src, sv, e.Delta))
        {
            return;
        }

        if (WheelScroll(sv, e.Delta))
        {
            e.Handled = true;
        }
    }

    private static bool HasScrollableChildInDirection(DependencyObject source, ScrollViewer ancestor, int delta)
    {
        DependencyObject? cur = source;
        while (cur is not null && !ReferenceEquals(cur, ancestor))
        {
            if (cur is ScrollViewer child && child.ScrollableHeight > 0.5)
            {
                bool canScrollUp = delta > 0 && child.VerticalOffset > 0.5;
                bool canScrollDown = delta < 0 && child.VerticalOffset < child.ScrollableHeight - 0.5;
                if (canScrollUp || canScrollDown) return true;
            }
            cur = cur is Visual ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ScrollViewer sv || e.OriginalSource is not DependencyObject src) return;

        // If user grabs the scrollbar thumb or clicks track, stop wheel inertia immediately so thumb drag has full control
        DependencyObject? cur = src;
        while (cur is not null && !ReferenceEquals(cur, sv))
        {
            if (cur is System.Windows.Controls.Primitives.ScrollBar)
            {
                StopAnimation(sv);
                return;
            }
            cur = cur is Visual ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur);
        }
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is ScrollViewer sv && e.Key is Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Up or Key.Down)
        {
            StopAnimation(sv);
        }
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer sv) StopAnimation(sv);
    }

    private static void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is ScrollViewer sv && !sv.IsVisible) StopAnimation(sv);
    }

    private static void StartAnimation(ScrollViewer sv, SmoothState state)
    {
        if (state.Animating) return;

        state.Animating = true;
        state.LastTimestamp = Stopwatch.GetTimestamp();
        state.RenderHandler = (_, _) => StepFrame(sv, state);
        CompositionTarget.Rendering += state.RenderHandler;
    }

    private static void StepFrame(ScrollViewer sv, SmoothState state)
    {
        if (!state.Animating || !sv.IsVisible)
        {
            StopAnimation(sv);
            return;
        }

        long now = Stopwatch.GetTimestamp();
        double dt = (now - state.LastTimestamp) / (double)Stopwatch.Frequency;
        state.LastTimestamp = now;
        dt = Math.Clamp(dt, 0.001, 0.050);

        // Re-clamp target in case content shrunk mid-scroll
        double maxScroll = Math.Max(0.0, sv.ScrollableHeight);
        if (state.TargetOffset > maxScroll) state.TargetOffset = maxScroll;
        if (state.TargetOffset < 0.0) state.TargetOffset = 0.0;

        double diff = state.TargetOffset - state.CurrentOffset;
        if (Math.Abs(diff) <= SettleEpsilon)
        {
            ApplyOffset(sv, state, state.TargetOffset);
            StopAnimation(sv);
            return;
        }

        double alpha = 1.0 - Math.Exp(-DecayRate * dt);
        double next = state.CurrentOffset + (diff * alpha);
        ApplyOffset(sv, state, next);
    }

    private static void ApplyOffset(ScrollViewer sv, SmoothState state, double offset)
    {
        state.CurrentOffset = offset;
        sv.ScrollToVerticalOffset(offset);
    }

    private static void StopAnimation(ScrollViewer sv)
    {
        if (!States.TryGetValue(sv, out var state) || !state.Animating) return;
        state.Animating = false;
        if (state.RenderHandler is not null)
        {
            CompositionTarget.Rendering -= state.RenderHandler;
            state.RenderHandler = null;
        }
    }
}
