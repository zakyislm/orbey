using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Winch.Core.Win32;

namespace Winch.UI.Modals;

public enum ModalResizeAxes
{
    None,
    Horizontal,
    Both
}

/// <summary>
/// Jitter-free 8-direction edge/corner resize overlay for frameless AllowsTransparency Liquid Glass windows.
/// Uses screen-space cursor deltas (zero Left/Top feedback oscillation) and integrates with LiveGlassBackdrop.
/// </summary>
public static class ModalResizeHelper
{
    private const double EdgeThickness = 5.0;
    private const double CornerSize = 11.0;

    private static readonly ControlTemplate TransparentThumbTemplate = BuildTransparentTemplate();

    public static Grid CreateResizeOverlay(
        Window window,
        ModalResizeAxes axes,
        double minWidth = 0,
        double minHeight = 0,
        double maxWidth = 0,
        double maxHeight = 0,
        Action? onResizeStart = null,
        Action? onResized = null,
        Action? onResizeEnd = null)
    {
        var overlay = new Grid { Background = null };
        Panel.SetZIndex(overlay, 100);
        if (axes == ModalResizeAxes.None) return overlay;

        void AddHandle(
            HorizontalAlignment hAlign,
            VerticalAlignment vAlign,
            double? width,
            double? height,
            Thickness margin,
            Cursor cursor,
            int dxDir,
            int dyDir)
        {
            var thumb = new Thumb
            {
                Template = TransparentThumbTemplate,
                HorizontalAlignment = hAlign,
                VerticalAlignment = vAlign,
                Margin = margin,
                Cursor = cursor,
                Focusable = false
            };
            if (width.HasValue) thumb.Width = width.Value;
            if (height.HasValue) thumb.Height = height.Value;

            Point startCursor = default;
            double startLeft = 0, startTop = 0, startW = 0, startH = 0;

            thumb.DragStarted += (_, _) =>
            {
                startCursor = GetCursorDip(window);
                startLeft = window.Left;
                startTop = window.Top;
                startW = window.ActualWidth > 0 ? window.ActualWidth : (double.IsNaN(window.Width) ? 240 : window.Width);
                startH = window.ActualHeight > 0 ? window.ActualHeight : (double.IsNaN(window.Height) ? 160 : window.Height);

                if (dyDir != 0 || window.SizeToContent == SizeToContent.WidthAndHeight)
                {
                    if (window.SizeToContent != SizeToContent.Manual)
                    {
                        window.SizeToContent = SizeToContent.Manual;
                        window.Width = startW;
                        window.Height = startH;
                    }
                }
                else if (dxDir != 0 && window.SizeToContent == SizeToContent.Width)
                {
                    window.SizeToContent = SizeToContent.Manual;
                    window.Width = startW;
                }

                onResizeStart?.Invoke();
            };

            thumb.DragDelta += (_, _) =>
            {
                var cur = GetCursorDip(window);
                double dx = cur.X - startCursor.X;
                double dy = cur.Y - startCursor.Y;

                var wa = SystemParameters.WorkArea;
                double effMinW = window.MinWidth > 0 ? window.MinWidth : (minWidth > 0 ? minWidth : 160);
                double effMinH = window.MinHeight > 0 ? window.MinHeight : (minHeight > 0 ? minHeight : 80);
                double effMaxW = maxWidth > 0 ? maxWidth : Math.Max(effMinW, wa.Width - 24);
                double effMaxH = maxHeight > 0 ? maxHeight : Math.Max(effMinH, wa.Height - 24);

                bool changed = false;

                if (dxDir == 1)
                {
                    double nw = Math.Clamp(startW + dx, effMinW, effMaxW);
                    if (Math.Abs(window.Width - nw) > 0.25)
                    {
                        window.Width = nw;
                        changed = true;
                    }
                }
                else if (dxDir == -1)
                {
                    double nw = Math.Clamp(startW - dx, effMinW, effMaxW);
                    double nl = startLeft + (startW - nw);
                    if (Math.Abs(window.Width - nw) > 0.25 || Math.Abs(window.Left - nl) > 0.25)
                    {
                        window.Left = nl;
                        window.Width = nw;
                        changed = true;
                    }
                }

                if (dyDir == 1)
                {
                    double nh = Math.Clamp(startH + dy, effMinH, effMaxH);
                    if (Math.Abs(window.Height - nh) > 0.25)
                    {
                        window.Height = nh;
                        changed = true;
                    }
                }
                else if (dyDir == -1)
                {
                    double nh = Math.Clamp(startH - dy, effMinH, effMaxH);
                    double nt = startTop + (startH - nh);
                    if (Math.Abs(window.Height - nh) > 0.25 || Math.Abs(window.Top - nt) > 0.25)
                    {
                        window.Top = nt;
                        window.Height = nh;
                        changed = true;
                    }
                }

                if (changed) onResized?.Invoke();
            };

            thumb.DragCompleted += (_, _) =>
            {
                onResizeEnd?.Invoke();
            };

            overlay.Children.Add(thumb);
        }

        double edgeInset = axes == ModalResizeAxes.Both ? CornerSize : 6.0;

        // Horizontal edges (West & East)
        AddHandle(HorizontalAlignment.Left, VerticalAlignment.Stretch, EdgeThickness, null,
            new Thickness(0, edgeInset, 0, edgeInset), Cursors.SizeWE, -1, 0);
        AddHandle(HorizontalAlignment.Right, VerticalAlignment.Stretch, EdgeThickness, null,
            new Thickness(0, edgeInset, 0, edgeInset), Cursors.SizeWE, 1, 0);

        if (axes == ModalResizeAxes.Both)
        {
            // Vertical edges (North & South)
            AddHandle(HorizontalAlignment.Stretch, VerticalAlignment.Top, null, EdgeThickness,
                new Thickness(CornerSize, 0, CornerSize, 0), Cursors.SizeNS, 0, -1);
            AddHandle(HorizontalAlignment.Stretch, VerticalAlignment.Bottom, null, EdgeThickness,
                new Thickness(CornerSize, 0, CornerSize, 0), Cursors.SizeNS, 0, 1);

            // 4 Diagonal corners
            AddHandle(HorizontalAlignment.Left, VerticalAlignment.Top, CornerSize, CornerSize,
                new Thickness(0), Cursors.SizeNWSE, -1, -1);
            AddHandle(HorizontalAlignment.Right, VerticalAlignment.Top, CornerSize, CornerSize,
                new Thickness(0), Cursors.SizeNESW, 1, -1);
            AddHandle(HorizontalAlignment.Left, VerticalAlignment.Bottom, CornerSize, CornerSize,
                new Thickness(0), Cursors.SizeNESW, -1, 1);
            AddHandle(HorizontalAlignment.Right, VerticalAlignment.Bottom, CornerSize, CornerSize,
                new Thickness(0), Cursors.SizeNWSE, 1, 1);
        }

        return overlay;
    }

    private static Point GetCursorDip(Window window)
    {
        if (!NativeMethods.GetCursorPos(out var pt)) return new Point(0, 0);
        var source = PresentationSource.FromVisual(window);
        if (source?.CompositionTarget is not null)
        {
            return source.CompositionTarget.TransformFromDevice.Transform(new Point(pt.X, pt.Y));
        }
        return new Point(pt.X, pt.Y);
    }

    private static ControlTemplate BuildTransparentTemplate()
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        return new ControlTemplate(typeof(Thumb)) { VisualTree = borderFactory };
    }
}
