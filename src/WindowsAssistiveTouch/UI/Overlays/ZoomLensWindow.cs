using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WindowsAssistiveTouch.Core.Win32;
using WindowsAssistiveTouch.Features.Screenshot;

namespace WindowsAssistiveTouch.UI.Overlays;

/// <summary>
/// Live click-through circular magnifier lens that follows the cursor at ~45fps.
/// </summary>
public sealed class ZoomLensWindow : Window
{
    private const double LensSize = 240;
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly DispatcherTimer _timer;
    private double _zoomFactor = 2.0;

    public ZoomLensWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        IsHitTestVisible = false;
        Width = LensSize;
        Height = LensSize;

        var lensBorder = new Border
        {
            Width = LensSize,
            Height = LensSize,
            CornerRadius = new CornerRadius(LensSize / 2),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(2),
            ClipToBounds = true,
            Child = _image
        };
        lensBorder.Clip = new EllipseGeometry(new Point(LensSize / 2, LensSize / 2), LensSize / 2, LensSize / 2);
        Content = lensBorder;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT;
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, ex);
            NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
        };

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(22) };
        _timer.Tick += (_, _) => UpdateLens();
    }

    public void StartZoom(double zoomFactor)
    {
        _zoomFactor = Math.Clamp(zoomFactor, 1.25, 4.0);
        if (!IsVisible) Show();
        UpdateLens();
        _timer.Start();
    }

    public void StopZoom()
    {
        _timer.Stop();
        if (IsVisible) Hide();
        _image.Source = null;
    }

    private void UpdateLens()
    {
        if (!IsVisible) return;
        if (!NativeMethods.GetCursorPos(out var pt)) return;

        double scaleX = 1.0, scaleY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget is not null)
        {
            scaleX = src.CompositionTarget.TransformToDevice.M11;
            scaleY = src.CompositionTarget.TransformToDevice.M22;
        }

        // Center lens on cursor in DIPs
        Left = (pt.X / scaleX) - (LensSize / 2.0);
        Top = (pt.Y / scaleY) - (LensSize / 2.0);

        int capW = Math.Max(16, (int)Math.Round((LensSize * scaleX) / _zoomFactor));
        int capH = Math.Max(16, (int)Math.Round((LensSize * scaleY) / _zoomFactor));
        int capX = pt.X - capW / 2;
        int capY = pt.Y - capH / 2;

        _image.Source = ScreenshotCaptureService.CaptureRectPixels(capX, capY, capW, capH);
    }
}
