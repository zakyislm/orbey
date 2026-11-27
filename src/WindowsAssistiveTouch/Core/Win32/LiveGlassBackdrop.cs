using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WindowsAssistiveTouch.Core.Win32;

/// <summary>
/// Zero-idle-CPU GPU Liquid Glass backdrop engine with automatic backdrop luminance detection.
/// Captures behind the window before Show(), during drag, and automatically whenever the user
/// switches foreground apps behind the modal (via EVENT_SYSTEM_FOREGROUND), while keeping
/// WDA_NONE at rest so Windows Snipping Tool always sees the UI cleanly.
/// </summary>
public sealed class LiveGlassBackdrop : IDisposable
{
    private readonly Window _window;
    private readonly Image _backdropImage;
    private readonly BlurEffect _blurEffect;
    private readonly ScaleTransform _lensScale;
    private readonly NativeMethods.WinEventDelegate _winEventDelegate;
    private readonly NativeMethods.LowLevelMouseProc _mouseHookProc;
    private readonly DispatcherTimer _scrollRefreshTimer;
    private IntPtr _foregroundHook;
    private IntPtr _mouseHook;
    private double _normalizedBlur;
    private bool _isEnabled = true;
    private bool _isDragging;
    private bool _isScrolling;
    private bool _refreshInFlight;
    private long _lastDragCaptureTick;
    private long _lastWheelTick;
    private bool _disposed;

    public Border Host { get; }
    public bool IsBrightBackdrop { get; private set; }
    public event Action<bool>? BackdropBrightnessChanged;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;
            _isEnabled = value;
            Host.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            if (!value)
            {
                UnhookForegroundEvents();
                _backdropImage.Source = null;
            }
            else if (_window.IsVisible)
            {
                HookForegroundEvents();
                _ = RefreshBehindVisibleWindowAsync();
            }
        }
    }

    public LiveGlassBackdrop(Window window, double cornerRadius = 16)
    {
        _window = window;
        _winEventDelegate = OnForegroundWindowChanged;
        _mouseHookProc = OnLowLevelMouse;
        _scrollRefreshTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33) // ~30fps ONLY during active scroll burst
        };
        _scrollRefreshTimer.Tick += OnScrollRefreshTick;

        _blurEffect = new BlurEffect
        {
            Radius = 2.5,
            KernelType = KernelType.Gaussian,
            RenderingBias = RenderingBias.Performance
        };

        _lensScale = new ScaleTransform(1.03, 1.03);

        _backdropImage = new Image
        {
            Stretch = Stretch.Fill,
            Effect = _blurEffect,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _lensScale,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(_backdropImage, BitmapScalingMode.LowQuality);

        // Canvas always measures to (0,0) so the captured bitmap NEVER inflates SizeToContent windows
        var canvas = new Canvas { IsHitTestVisible = false };
        canvas.Children.Add(_backdropImage);

        Host = new Border
        {
            CornerRadius = new CornerRadius(cornerRadius),
            ClipToBounds = true,
            IsHitTestVisible = false,
            Child = canvas
        };

        Host.SizeChanged += (_, _) =>
        {
            if (Host.ActualWidth > 0 && Host.ActualHeight > 0)
            {
                _backdropImage.Width = Host.ActualWidth;
                _backdropImage.Height = Host.ActualHeight;
                Host.Clip = new RectangleGeometry(
                    new Rect(0, 0, Host.ActualWidth, Host.ActualHeight),
                    cornerRadius, cornerRadius);
            }
        };

        _window.IsVisibleChanged += (_, _) =>
        {
            if (_window.IsVisible && _isEnabled)
            {
                HookForegroundEvents();
            }
            else
            {
                UnhookForegroundEvents();
                if (!_window.IsVisible)
                {
                    _backdropImage.Source = null;
                }
            }
        };

        _window.LocationChanged += (_, _) =>
        {
            if (!_isEnabled || !_isDragging || !_window.IsVisible) return;
            long now = Environment.TickCount64;
            if (now - _lastDragCaptureTick >= 33)
            {
                _lastDragCaptureTick = now;
                CaptureCurrentBounds();
            }
        };

        _window.Closed += (_, _) => Dispose();
    }

    public void SetBlur(double normalizedBlur)
    {
        _normalizedBlur = Math.Clamp(normalizedBlur, 0.0, 1.0);
        double downscale = _normalizedBlur < 0.15 ? 1.0 : 0.5;
        _blurEffect.Radius = (2.5 + _normalizedBlur * 36.0) * downscale;
        double scale = 1.03 + _normalizedBlur * 0.08;
        _lensScale.ScaleX = scale;
        _lensScale.ScaleY = scale;
    }

    public void BeginDrag()
    {
        if (!_isEnabled) return;
        _isDragging = true;
        LiquidGlassHelper.SetExcludeFromCapture(_window, true);
    }

    public void EndDrag()
    {
        if (!_isDragging) return;
        if (_isEnabled && _window.IsVisible)
        {
            CaptureCurrentBounds();
        }
        _isDragging = false;
        LiquidGlassHelper.SetExcludeFromCapture(_window, false);
    }

    /// <summary>
    /// Captures the screen region at the given DIP rectangle (called right before Show() while hidden).
    /// </summary>
    public void CaptureRegion(double leftDip, double topDip, double widthDip, double heightDip, Window? dpiReference = null)
    {
        if (_disposed || !_isEnabled || widthDip <= 1 || heightDip <= 1) return;

        double scaleX = 1.0, scaleY = 1.0;
        var source = PresentationSource.FromVisual(dpiReference ?? _window);
        if (source?.CompositionTarget is not null)
        {
            scaleX = source.CompositionTarget.TransformToDevice.M11;
            scaleY = source.CompositionTarget.TransformToDevice.M22;
        }

        int srcX = (int)Math.Round(leftDip * scaleX);
        int srcY = (int)Math.Round(topDip * scaleY);
        int srcW = Math.Max(1, (int)Math.Round(widthDip * scaleX));
        int srcH = Math.Max(1, (int)Math.Round(heightDip * scaleY));

        double captureScale = _normalizedBlur < 0.15 ? 0.75 : 0.5;
        int dstW = Math.Max(1, (int)Math.Round(srcW * captureScale));
        int dstH = Math.Max(1, (int)Math.Round(srcH * captureScale));

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;

            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            hBitmap = NativeMethods.CreateCompatibleBitmap(screenDc, dstW, dstH);
            if (hBitmap == IntPtr.Zero) return;

            oldObj = NativeMethods.SelectObject(memDc, hBitmap);
            NativeMethods.SetStretchBltMode(memDc, NativeMethods.COLORONCOLOR);
            NativeMethods.StretchBlt(memDc, 0, 0, dstW, dstH, screenDc, srcX, srcY, srcW, srcH, NativeMethods.SRCCOPY);

            var bmpSource = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmpSource.Freeze();

            _backdropImage.Source = bmpSource;
            UpdateBackdropLuminance(bmpSource);
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldObj);
            if (hBitmap != IntPtr.Zero) NativeMethods.DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public void CaptureCurrentBounds()
    {
        if (!_isEnabled || _window.ActualWidth <= 1 || _window.ActualHeight <= 1) return;
        CaptureRegion(_window.Left, _window.Top, _window.ActualWidth, _window.ActualHeight);
    }

    private void UpdateBackdropLuminance(BitmapSource bmp)
    {
        try
        {
            int w = bmp.PixelWidth;
            int h = bmp.PixelHeight;
            if (w < 4 || h < 4) return;

            byte[] px = new byte[4];
            double totalLum = 0;
            int samples = 0;
            for (int gy = 1; gy <= 3; gy++)
            {
                int py = Math.Clamp(h * gy / 4, 0, h - 1);
                for (int gx = 1; gx <= 3; gx++)
                {
                    int pxX = Math.Clamp(w * gx / 4, 0, w - 1);
                    bmp.CopyPixels(new Int32Rect(pxX, py, 1, 1), px, 4, 0);
                    // BGRA32
                    totalLum += (0.114 * px[0]) + (0.587 * px[1]) + (0.299 * px[2]);
                    samples++;
                }
            }

            bool bright = samples > 0 && (totalLum / samples) > 160;
            if (bright != IsBrightBackdrop)
            {
                IsBrightBackdrop = bright;
                BackdropBrightnessChanged?.Invoke(bright);
            }
        }
        catch
        {
            // Ignore sampling errors on unusual pixel formats
        }
    }

    private void HookForegroundEvents()
    {
        if (_disposed) return;
        if (_foregroundHook == IntPtr.Zero)
        {
            _foregroundHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _winEventDelegate,
                0, 0,
                NativeMethods.WINEVENT_OUTOFCONTEXT);
        }
        if (_mouseHook == IntPtr.Zero)
        {
            _mouseHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL,
                _mouseHookProc,
                IntPtr.Zero,
                0);
        }
    }

    private void UnhookForegroundEvents()
    {
        StopScrollBurst();
        if (_foregroundHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }

    private IntPtr OnLowLevelMouse(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_disposed && _isEnabled && _window.IsVisible)
        {
            int msg = wParam.ToInt32();
            if (msg == NativeMethods.WM_MOUSEWHEEL || msg == NativeMethods.WM_MOUSEHWHEEL)
            {
                _lastWheelTick = Environment.TickCount64;
                if (!_isScrolling)
                {
                    _window.Dispatcher.BeginInvoke(StartScrollBurst);
                }
            }
        }
        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void StartScrollBurst()
    {
        if (_disposed || !_isEnabled || !_window.IsVisible || _isScrolling) return;
        _isScrolling = true;
        LiquidGlassHelper.SetExcludeFromCapture(_window, true);
        _scrollRefreshTimer.Start();
    }

    private void OnScrollRefreshTick(object? sender, EventArgs e)
    {
        if (_disposed || !_isEnabled || !_window.IsVisible)
        {
            StopScrollBurst();
            return;
        }

        CaptureCurrentBounds();

        // Keep refreshing for 260ms after last wheel tick so smooth-scroll inertia finishes cleanly, then restore WDA_NONE
        if (Environment.TickCount64 - _lastWheelTick >= 260)
        {
            StopScrollBurst();
        }
    }

    private void StopScrollBurst()
    {
        if (!_isScrolling) return;
        _scrollRefreshTimer.Stop();
        _isScrolling = false;
        if (!_isDragging)
        {
            LiquidGlassHelper.SetExcludeFromCapture(_window, false);
        }
    }

    private void OnForegroundWindowChanged(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_disposed || !_isEnabled || _isDragging || !_window.IsVisible || hwnd == IntPtr.Zero) return;

        // Ignore our own app windows and Windows Snipping Tool overlays
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == (uint)Environment.ProcessId) return;

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            string name = proc.ProcessName;
            if (name.Equals("ScreenClippingHost", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("SnippingTool", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
        catch
        {
            // Process may have exited
        }

        _ = RefreshBehindVisibleWindowAsync();
    }

    /// <summary>
    /// Temporarily excludes the window for 1 DWM frame (~25ms), captures the newly visible app behind it,
    /// and immediately restores WDA_NONE so screen capture keeps working.
    /// </summary>
    public async Task RefreshBehindVisibleWindowAsync()
    {
        if (_disposed || !_isEnabled || _isDragging || _refreshInFlight || !_window.IsVisible) return;
        _refreshInFlight = true;
        try
        {
            LiquidGlassHelper.SetExcludeFromCapture(_window, true);
            await Task.Delay(30);
            if (!_disposed && _isEnabled && _window.IsVisible)
            {
                CaptureCurrentBounds();
            }
        }
        finally
        {
            if (!_isDragging)
            {
                LiquidGlassHelper.SetExcludeFromCapture(_window, false);
            }
            _refreshInFlight = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnhookForegroundEvents();
        _backdropImage.Source = null;
    }
}
