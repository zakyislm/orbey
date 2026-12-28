using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Winch.Core.Win32;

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
    private IntPtr _moveSizeHook;
    private IntPtr _windowStateHook;
    private IntPtr _mouseHook;
    private double _normalizedBlur;
    private bool _isEnabled = true;
    private bool _isDragging;
    private bool _isMorphing;
    private bool _isScrolling;
    private bool _refreshInFlight;
    private bool _pendingRefresh;
    private CancellationTokenSource? _settleCts;
    private long _lastDragCaptureTick;
    private long _lastWheelTick;
    private byte[]? _pixelBuffer;
    private bool _disposed;

    // Precomputed 256-entry fixed-point (0..256) LUTs for <0.05ms per-pixel local contrast protection
    private static readonly int[] DarkScaleLut = BuildDarkScaleLut();
    private static readonly int[] LightMixLut = BuildLightMixLut();

    private static int[] BuildDarkScaleLut()
    {
        var lut = new int[256];
        const double knee = 80.0;
        const double slope = 32.0 / 175.0; // Compress 80..255 -> 80..112
        for (int lum = 0; lum < 256; lum++)
        {
            if (lum <= 80) lut[lum] = 256;
            else
            {
                double target = knee + ((lum - knee) * slope);
                lut[lum] = Math.Clamp((int)Math.Round((target / lum) * 256.0), 0, 256);
            }
        }
        return lut;
    }

    private static int[] BuildLightMixLut()
    {
        var lut = new int[256];
        const double knee = 175.0;
        const double floorLum = 148.0;
        const double slope = (knee - floorLum) / knee; // Lift 0..175 -> 148..175
        for (int lum = 0; lum < 256; lum++)
        {
            if (lum >= 175) lut[lum] = 0;
            else
            {
                double target = floorLum + (lum * slope);
                double t = Math.Clamp((target - lum) / Math.Max(1.0, 242.0 - lum), 0.0, 1.0);
                lut[lum] = Math.Clamp((int)Math.Round(t * 256.0), 0, 256);
            }
        }
        return lut;
    }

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
            if (!_isEnabled || !_isDragging || _isMorphing || !_window.IsVisible) return;
            long now = Environment.TickCount64;
            if (now - _lastDragCaptureTick >= 8)
            {
                _lastDragCaptureTick = now;
                CaptureCurrentBounds();
            }
        };

        _window.SizeChanged += (_, _) =>
        {
            if (!_isEnabled || !_isDragging || _isMorphing || !_window.IsVisible) return;
            long now = Environment.TickCount64;
            if (now - _lastDragCaptureTick >= 12)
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
        _lastDragCaptureTick = 0;
        LiquidGlassHelper.SetExcludeFromCapture(_window, true);
        // Synchronize one DWM frame so the very first drag pixel never captures our own window
        try { NativeMethods.DwmFlush(); } catch { }
    }

    public void EndDrag()
    {
        if (!_isDragging) return;
        if (_isEnabled && _window.IsVisible)
        {
            CaptureCurrentBounds();
        }
        _isDragging = false;
        _isMorphing = false;
        LiquidGlassHelper.SetExcludeFromCapture(_window, false);
    }

    public void BeginMorph()
    {
        if (!_isEnabled || _isMorphing) return;
        _isMorphing = true;
        _isDragging = true;
        _lastDragCaptureTick = 0;
        LiquidGlassHelper.SetExcludeFromCapture(_window, true);
        try { NativeMethods.DwmFlush(); } catch { }
    }

    public void CaptureMorphFrame(double leftDip, double topDip, double widthDip, double heightDip)
    {
        if (!_isEnabled || !_isMorphing || !_window.IsVisible) return;
        long now = Environment.TickCount64;
        if (now - _lastDragCaptureTick < 8) return;
        _lastDragCaptureTick = now;
        CaptureRegion(leftDip, topDip, widthDip, heightDip);
    }

    public void EndMorph()
    {
        if (!_isMorphing) return;
        if (_isEnabled && _window.IsVisible)
        {
            double w = !double.IsNaN(_window.Width) && _window.Width > 1 ? _window.Width : _window.ActualWidth;
            double h = !double.IsNaN(_window.Height) && _window.Height > 1 ? _window.Height : _window.ActualHeight;
            CaptureRegion(_window.Left, _window.Top, w, h);
        }
        _isMorphing = false;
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

        double captureScale = _normalizedBlur < 0.12 ? 0.75 : (_normalizedBlur < 0.45 ? 0.45 : 0.28);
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

            ApplyAdaptiveBackdrop(bmpSource);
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

    private void ApplyAdaptiveBackdrop(BitmapSource raw)
    {
        try
        {
            BitmapSource src = (raw.Format == PixelFormats.Bgr32 || raw.Format == PixelFormats.Bgra32)
                ? raw
                : new FormatConvertedBitmap(raw, PixelFormats.Bgr32, null, 0);

            int w = src.PixelWidth;
            int h = src.PixelHeight;
            if (w < 4 || h < 4)
            {
                _backdropImage.Source = raw;
                return;
            }

            int stride = w * 4;
            int byteCount = stride * h;
            if (_pixelBuffer is null || _pixelBuffer.Length < byteCount)
            {
                _pixelBuffer = new byte[byteCount];
            }

            src.CopyPixels(_pixelBuffer, stride, 0);

            // 1. 5x5 luminance sampling with hysteresis for stable whole-window Dark/Light auto-contrast
            double totalLum = 0;
            int samples = 0;
            for (int gy = 1; gy <= 5; gy++)
            {
                int py = Math.Clamp(h * gy / 6, 0, h - 1);
                int rowOff = py * stride;
                for (int gx = 1; gx <= 5; gx++)
                {
                    int pxX = Math.Clamp(w * gx / 6, 0, w - 1);
                    int idx = rowOff + (pxX * 4);
                    totalLum += (0.114 * _pixelBuffer[idx]) + (0.587 * _pixelBuffer[idx + 1]) + (0.299 * _pixelBuffer[idx + 2]);
                    samples++;
                }
            }

            double meanLum = samples > 0 ? totalLum / samples : 0;
            bool bright = IsBrightBackdrop ? meanLum >= 132.0 : meanLum > 148.0;

            // 2. Integer-LUT local soft-knee contrast protection (<0.05ms per frame)
            byte[] buf = _pixelBuffer;
            if (!bright)
            {
                int[] lut = DarkScaleLut;
                for (int i = 0; i < byteCount; i += 4)
                {
                    int b = buf[i];
                    int g = buf[i + 1];
                    int r = buf[i + 2];
                    int lum = (29 * b + 150 * g + 77 * r) >> 8;
                    if (lum > 80)
                    {
                        int s = lut[lum];
                        buf[i] = (byte)((b * s) >> 8);
                        buf[i + 1] = (byte)((g * s) >> 8);
                        buf[i + 2] = (byte)((r * s) >> 8);
                    }
                }
            }
            else
            {
                int[] lut = LightMixLut;
                for (int i = 0; i < byteCount; i += 4)
                {
                    int b = buf[i];
                    int g = buf[i + 1];
                    int r = buf[i + 2];
                    int lum = (29 * b + 150 * g + 77 * r) >> 8;
                    if (lum < 175)
                    {
                        int t = lut[lum];
                        buf[i] = (byte)(b + (((248 - b) * t) >> 8));
                        buf[i + 1] = (byte)(g + (((244 - g) * t) >> 8));
                        buf[i + 2] = (byte)(r + (((242 - r) * t) >> 8));
                    }
                }
            }

            var adapted = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, _pixelBuffer, stride);
            adapted.Freeze();
            _backdropImage.Source = adapted;

            if (bright != IsBrightBackdrop)
            {
                IsBrightBackdrop = bright;
                BackdropBrightnessChanged?.Invoke(bright);
            }
        }
        catch
        {
            _backdropImage.Source = raw;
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
        if (_moveSizeHook == IntPtr.Zero)
        {
            _moveSizeHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_MOVESIZEEND,
                NativeMethods.EVENT_SYSTEM_MOVESIZEEND,
                IntPtr.Zero,
                _winEventDelegate,
                0, 0,
                NativeMethods.WINEVENT_OUTOFCONTEXT);
        }
        if (_windowStateHook == IntPtr.Zero)
        {
            _windowStateHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_SWITCHEND,
                NativeMethods.EVENT_SYSTEM_MINIMIZEEND,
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
        _settleCts?.Cancel();
        _settleCts = null;
        if (_foregroundHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        if (_moveSizeHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_moveSizeHook);
            _moveSizeHook = IntPtr.Zero;
        }
        if (_windowStateHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_windowStateHook);
            _windowStateHook = IntPtr.Zero;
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

        // If the cursor is inside our own window, the user is scrolling our UI (not the desktop behind it).
        // Skip desktop recapture so Winch's own ScrollViewers run at full 60/144fps with zero flicker.
        if (IsCursorInsideWindow()) return;

        _isScrolling = true;
        LiquidGlassHelper.SetExcludeFromCapture(_window, true);
        _scrollRefreshTimer.Start();
    }

    private bool IsCursorInsideWindow()
    {
        if (!NativeMethods.GetCursorPos(out var pt)) return false;
        var source = PresentationSource.FromVisual(_window);
        Point dip = source?.CompositionTarget is not null
            ? source.CompositionTarget.TransformFromDevice.Transform(new Point(pt.X, pt.Y))
            : new Point(pt.X, pt.Y);
        return dip.X >= _window.Left &&
               dip.X <= _window.Left + _window.ActualWidth &&
               dip.Y >= _window.Top &&
               dip.Y <= _window.Top + _window.ActualHeight;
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
        if (_disposed || !_isEnabled || _isDragging || !_window.IsVisible) return;

        // Ignore our own app windows and Windows Snipping Tool overlays
        if (hwnd != IntPtr.Zero)
        {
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
        }

        ScheduleBackdropRefreshWithSettle();
    }

    /// <summary>
    /// Captures once quickly (~35ms) and once again after Windows 11 window restore/switch animation settles (~240ms).
    /// </summary>
    private void ScheduleBackdropRefreshWithSettle()
    {
        _ = RefreshBehindVisibleWindowAsync();

        _settleCts?.Cancel();
        var cts = new CancellationTokenSource();
        _settleCts = cts;
        _ = RunSettledRefreshAsync(cts.Token);
    }

    private async Task RunSettledRefreshAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(75, ct);
            if (!ct.IsCancellationRequested && !_disposed && _isEnabled && !_isDragging && _window.IsVisible)
            {
                await RefreshBehindVisibleWindowAsync();
            }

            await Task.Delay(145, ct);
            if (!ct.IsCancellationRequested && !_disposed && _isEnabled && !_isDragging && _window.IsVisible)
            {
                await RefreshBehindVisibleWindowAsync();
            }
        }
        catch (TaskCanceledException) { }
    }

    /// <summary>
    /// Temporarily excludes the window for 1 DWM VSync frame (~7-16ms), captures the newly visible app behind it,
    /// and immediately restores WDA_NONE so screen capture keeps working.
    /// </summary>
    public async Task RefreshBehindVisibleWindowAsync()
    {
        if (_disposed || !_isEnabled || _isDragging || !_window.IsVisible) return;
        if (_refreshInFlight)
        {
            _pendingRefresh = true;
            return;
        }

        _refreshInFlight = true;
        try
        {
            do
            {
                _pendingRefresh = false;
                LiquidGlassHelper.SetExcludeFromCapture(_window, true);
                await Task.Run(() =>
                {
                    try { NativeMethods.DwmFlush(); }
                    catch { Thread.Sleep(16); }
                });
                if (!_disposed && _isEnabled && _window.IsVisible)
                {
                    CaptureCurrentBounds();
                }
                if (!_isDragging)
                {
                    LiquidGlassHelper.SetExcludeFromCapture(_window, false);
                }
            }
            while (_pendingRefresh && !_disposed && _isEnabled && !_isDragging && _window.IsVisible);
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
