using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WindowsAssistiveTouch.Core.Win32;

public static class WindowPositionHelper
{
    public static Rect GetWorkAreaDip(Window referenceWindow)
    {
        var hwnd = new WindowInteropHelper(referenceWindow).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var hMonitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (hMonitor != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMonitor, ref info))
            {
                var source = PresentationSource.FromVisual(referenceWindow);
                var work = info.rcWork;
                if (source?.CompositionTarget is not null)
                {
                    var m = source.CompositionTarget.TransformFromDevice;
                    var tl = m.Transform(new Point(work.Left, work.Top));
                    var br = m.Transform(new Point(work.Right, work.Bottom));
                    return new Rect(tl, br);
                }
                return new Rect(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
            }
        }

        return SystemParameters.WorkArea;
    }

    public static void PlaceNearAnchor(Window modal, Window anchor, double margin = 12, double gap = 12)
    {
        var area = GetWorkAreaDip(anchor);

        double width = ResolveExtent(modal.ActualWidth, modal.Width, modal.MinWidth, modal.DesiredSize.Width,
            (modal.Content as UIElement)?.DesiredSize.Width ?? 0, 296);
        double height = ResolveExtent(modal.ActualHeight, modal.Height, modal.MinHeight, modal.DesiredSize.Height,
            (modal.Content as UIElement)?.DesiredSize.Height ?? 0, 296);

        // Prefer right of anchor; flip to left if it would overflow the right edge
        double targetLeft = anchor.Left + anchor.Width + gap;
        if (targetLeft + width > area.Right - margin)
        {
            targetLeft = anchor.Left - width - gap;
        }

        // Prefer aligned with anchor top; shift upward if it would overflow the bottom edge
        double targetTop = anchor.Top;
        if (targetTop + height > area.Bottom - margin)
        {
            targetTop = anchor.Top + anchor.Height - height;
        }

        modal.Left = ClampToRange(targetLeft, area.Left + margin, area.Right - width - margin);
        modal.Top = ClampToRange(targetTop, area.Top + margin, area.Bottom - height - margin);
    }

    public static void ClampInsideScreen(Window window, double margin = 12)
    {
        var area = GetWorkAreaDip(window);
        double width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        double height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
        if (double.IsNaN(width) || double.IsNaN(height)) return;

        window.Left = ClampToRange(window.Left, area.Left + margin, area.Right - width - margin);
        window.Top = ClampToRange(window.Top, area.Top + margin, area.Bottom - height - margin);
    }

    private static double ResolveExtent(double actual, double explicitSize, double minSize, double winDesired, double contentDesired, double fallback)
    {
        if (actual > 0) return actual;
        if (!double.IsNaN(explicitSize) && explicitSize > 0) return explicitSize;
        double desired = Math.Max(winDesired, contentDesired);
        if (desired > 0) return Math.Max(minSize, desired);
        return Math.Max(minSize, fallback);
    }

    private static double ClampToRange(double value, double min, double max)
    {
        if (max < min) return min;
        return Math.Clamp(value, min, max);
    }
}
