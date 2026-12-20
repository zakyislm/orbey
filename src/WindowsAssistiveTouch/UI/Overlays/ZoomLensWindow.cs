using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WindowsAssistiveTouch.Core.Win32;

namespace WindowsAssistiveTouch.UI.Overlays;

/// <summary>
/// Zero-allocation, VSync-locked 60fps click-through circular magnifier lens.
/// Reuses a single GDI DIBSection + WriteableBitmap and moves via single SetWindowPos for silky tracking.
/// </summary>
public sealed class ZoomLensWindow : Window
{
    private const double LensSize = 240;
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private double _zoomFactor = 2.0;
    private bool _running;

    private IntPtr _hwnd;
    private IntPtr _screenDc;
    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private int _bufW;
    private int _bufH;
    private WriteableBitmap? _wb;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;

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

        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.Linear);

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
            _hwnd = new WindowInteropHelper(this).Handle;
            int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT;
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);
            NativeMethods.SetWindowDisplayAffinity(_hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
            RefreshDpiScale();
        };

        Closed += (_, _) => ReleaseGdiBuffers();
    }

    public void StartZoom(double zoomFactor)
    {
        _zoomFactor = Math.Clamp(zoomFactor, 1.25, 4.0);
        if (!IsVisible) Show();
        RefreshDpiScale();

        if (!_running)
        {
            _running = true;
            CompositionTarget.Rendering += OnCompositionRendering;
        }
        UpdateLens();
    }

    public void StopZoom()
    {
        if (_running)
        {
            _running = false;
            CompositionTarget.Rendering -= OnCompositionRendering;
        }
        if (IsVisible) Hide();
        _image.Source = null;
        ReleaseGdiBuffers();
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_running && IsVisible)
        {
            UpdateLens();
        }
    }

    private void RefreshDpiScale()
    {
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget is not null)
        {
            _dpiScaleX = src.CompositionTarget.TransformToDevice.M11;
            _dpiScaleY = src.CompositionTarget.TransformToDevice.M22;
        }
    }

    private void EnsureBuffers(int w, int h)
    {
        if (_wb is not null && _bufW == w && _bufH == h && _memDc != IntPtr.Zero && _screenDc != IntPtr.Zero)
        {
            return;
        }

        ReleaseGdiBuffers();

        _screenDc = NativeMethods.GetDC(IntPtr.Zero);
        _memDc = NativeMethods.CreateCompatibleDC(_screenDc);

        var bmi = new NativeMethods.BITMAPINFO
        {
            bmiHeader = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down DIB matches WPF WriteableBitmap layout directly
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            }
        };

        _dibBitmap = NativeMethods.CreateDIBSection(_memDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
        _oldBitmap = NativeMethods.SelectObject(_memDc, _dibBitmap);

        _bufW = w;
        _bufH = h;
        _wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
        _image.Source = _wb;
    }

    private void ReleaseGdiBuffers()
    {
        if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero)
        {
            NativeMethods.SelectObject(_memDc, _oldBitmap);
            _oldBitmap = IntPtr.Zero;
        }
        if (_dibBitmap != IntPtr.Zero)
        {
            NativeMethods.DeleteObject(_dibBitmap);
            _dibBitmap = IntPtr.Zero;
        }
        if (_memDc != IntPtr.Zero)
        {
            NativeMethods.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        if (_screenDc != IntPtr.Zero)
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, _screenDc);
            _screenDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
        _wb = null;
        _bufW = 0;
        _bufH = 0;
    }

    private void UpdateLens()
    {
        if (!NativeMethods.GetCursorPos(out var pt)) return;

        int lensPxW = (int)Math.Round(LensSize * _dpiScaleX);
        int lensPxH = (int)Math.Round(LensSize * _dpiScaleY);

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                pt.X - lensPxW / 2,
                pt.Y - lensPxH / 2,
                0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
        else
        {
            Left = (pt.X / _dpiScaleX) - (LensSize / 2.0);
            Top = (pt.Y / _dpiScaleY) - (LensSize / 2.0);
        }

        int capW = Math.Max(16, (int)Math.Round(lensPxW / _zoomFactor));
        int capH = Math.Max(16, (int)Math.Round(lensPxH / _zoomFactor));
        EnsureBuffers(capW, capH);

        if (_wb is null || _dibBits == IntPtr.Zero) return;

        int capX = pt.X - capW / 2;
        int capY = pt.Y - capH / 2;

        NativeMethods.BitBlt(_memDc, 0, 0, capW, capH, _screenDc, capX, capY, NativeMethods.SRCCOPY);
        _wb.WritePixels(new Int32Rect(0, 0, capW, capH), _dibBits, capW * capH * 4, capW * 4);
    }
}
