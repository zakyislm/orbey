using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Winch.Core.Settings;
using Winch.Core.Win32;

namespace Winch.UI.Orb;

public partial class OrbWindow : Window
{
    private const int IdleDelayMs = 250;

    private readonly SettingsService _settingsService;
    private readonly Action _onTogglePopup;
    private readonly DispatcherTimer _idleWatchTimer;
    private readonly DispatcherTimer _recBlinkTimer;
    private bool _isRecording;
    private bool _recBlinkHigh = true;
    private bool _isAwake;
    private long _cursorLeftTick;
    private double _targetOpacity = 0.70;

    private bool _isDragging;
    private bool _movedDuringDrag;
    private Point _dragStartDip;
    private double _windowStartLeft;
    private double _windowStartTop;

    public event Action? FileDragOverOrb;
    public event Action<IDataObject>? FileDroppedOnOrb;

    public OrbWindow(SettingsService settingsService, Action onTogglePopup)
    {
        InitializeComponent();
        _settingsService = settingsService;
        _onTogglePopup = onTogglePopup;
        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            bool ok = !Modals.DropperModalWindow.IsInternalDragOut && UniversalFileDropHelper.CanAcceptDrag(e.Data);
            if (ok)
            {
                e.Effects = DragDropEffects.Copy;
                FileDragOverOrb?.Invoke();
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        };
        DragOver += (_, e) =>
        {
            bool ok = !Modals.DropperModalWindow.IsInternalDragOut && UniversalFileDropHelper.CanAcceptDrag(e.Data);
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (!Modals.DropperModalWindow.IsInternalDragOut && UniversalFileDropHelper.CanAcceptDrag(e.Data))
            {
                FileDroppedOnOrb?.Invoke(e.Data);
            }
            e.Handled = true;
        };

        _idleWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _idleWatchTimer.Tick += OnIdleWatchTick;

        _recBlinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _recBlinkTimer.Tick += (_, _) =>
        {
            _recBlinkHigh = !_recBlinkHigh;
            RecordingDot.Opacity = _recBlinkHigh ? 1.0 : 0.35;
        };

        SourceInitialized += (_, _) =>
        {
            LiquidGlassHelper.ConfigureOverlayWindow(this, noActivate: true);
            ApplySettings();
        };
    }

    public void SetRecordingIndicator(bool isRecording)
    {
        _isRecording = isRecording;
        if (isRecording)
        {
            _idleWatchTimer.Stop();
            _isAwake = true;
            _cursorLeftTick = 0;
            FadeToOpacity(0.96, 120);
            _recBlinkHigh = true;
            RecordingDot.Opacity = 1.0;
            RecordingDot.Visibility = Visibility.Visible;
            _recBlinkTimer.Start();
            EnsureTopmost();
        }
        else
        {
            _recBlinkTimer.Stop();
            RecordingDot.Visibility = Visibility.Collapsed;
            _cursorLeftTick = 0;
            _idleWatchTimer.Start();
        }
    }

    public void EnsureTopmost()
    {
        if (_settingsService.Current.EnableWinch && !IsVisible)
        {
            Show();
        }
        Topmost = true;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
    }

    public void ApplySettings()
    {
        var s = _settingsService.Current;
        Width = 48;
        Height = 48;
        OrbSurface.CornerRadius = new CornerRadius(24);
        ApplyOrbCoreColor(s.OrbColorHex);

        var workArea = SystemParameters.WorkArea;
        double startLeft = s.OrbLeft >= 0 ? s.OrbLeft : workArea.Right - Width - 24;
        double startTop = s.OrbTop >= 0 ? s.OrbTop : workArea.Bottom - Height - 96;
        Left = Math.Clamp(startLeft, workArea.Left, workArea.Right - Width);
        Top = Math.Clamp(startTop, workArea.Top, workArea.Bottom - Height);
        if (s.SnapToEdge)
        {
            SnapToNearestEdge();
            s.OrbLeft = Left;
            s.OrbTop = Top;
        }
        Opacity = 1.0;
        if (!IsCursorOverOrb() && !_isDragging && !_isRecording)
        {
            _idleWatchTimer.Stop();
            _isAwake = false;
            _cursorLeftTick = 0;
            _targetOpacity = s.IdleOpacity;
            OrbRoot.BeginAnimation(UIElement.OpacityProperty, null);
            OrbRoot.Opacity = s.IdleOpacity;
        }
        else if (_isRecording)
        {
            _targetOpacity = 0.96;
            OrbRoot.BeginAnimation(UIElement.OpacityProperty, null);
            OrbRoot.Opacity = 0.96;
        }

        if (!s.EnableWinch && IsVisible) Hide();
        else if (s.EnableWinch && !IsVisible) Show();
    }

    public void ApplyOrbCoreColor(string? hex)
    {
        var c = ThemeHelper.ParseHexColor(hex, Colors.White);
        OrbCore.Fill = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5,
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0xE6, c.R, c.G, c.B), 0.0),
                new GradientStop(Color.FromArgb(0x8C, c.R, c.G, c.B), 0.28),
                new GradientStop(Color.FromArgb(0x26, c.R, c.G, c.B), 0.62),
                new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 1.0)
            ]
        };
    }

    private Point GetCursorDip()
    {
        NativeMethods.GetCursorPos(out var pt);
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            return source.CompositionTarget.TransformFromDevice.Transform(new Point(pt.X, pt.Y));
        }
        return new Point(pt.X, pt.Y);
    }

    private bool IsCursorOverOrb()
    {
        if (!IsVisible) return false;
        if (!NativeMethods.GetCursorPos(out var pt)) return false;

        // Compare directly in Win32 physical screen pixels so fractional DPI (125%/150%) and multi-monitor never drift
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(hwnd, out var rc))
        {
            return pt.X >= rc.Left && pt.X <= rc.Right &&
                   pt.Y >= rc.Top && pt.Y <= rc.Bottom;
        }

        var dip = GetCursorDip();
        return dip.X >= Left && dip.X <= Left + Width &&
               dip.Y >= Top && dip.Y <= Top + Height;
    }

    private void WakeOrb()
    {
        _cursorLeftTick = 0;
        if (!_isAwake)
        {
            _isAwake = true;
            FadeToOpacity(0.96, 120);
        }
        if (!_idleWatchTimer.IsEnabled)
        {
            _idleWatchTimer.Start();
        }
    }

    private void OnIdleWatchTick(object? sender, EventArgs e)
    {
        if (_isRecording || _isDragging)
        {
            _cursorLeftTick = 0;
            return;
        }

        if (IsCursorOverOrb())
        {
            _cursorLeftTick = 0;
            return;
        }

        long now = Environment.TickCount64;
        if (_cursorLeftTick == 0)
        {
            _cursorLeftTick = now;
            return;
        }

        if (now - _cursorLeftTick >= IdleDelayMs)
        {
            _idleWatchTimer.Stop();
            _isAwake = false;
            _cursorLeftTick = 0;
            FadeToOpacity(_settingsService.Current.IdleOpacity, 300);
        }
    }

    private void FadeToOpacity(double target, int durationMs)
    {
        target = Math.Clamp(target, 0.15, 1.0);
        _targetOpacity = target;

        double from = OrbRoot.Opacity;
        if (Math.Abs(from - target) < 0.01)
        {
            OrbRoot.BeginAnimation(UIElement.OpacityProperty, null);
            OrbRoot.Opacity = target;
            return;
        }

        var anim = new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        anim.Completed += (_, _) =>
        {
            if (Math.Abs(_targetOpacity - target) < 0.005)
            {
                OrbRoot.BeginAnimation(UIElement.OpacityProperty, null);
                OrbRoot.Opacity = target;
            }
        };
        OrbRoot.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    private void OnMouseEnter(object sender, MouseEventArgs e)
    {
        WakeOrb();
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isDragging && _isAwake)
        {
            _cursorLeftTick = Environment.TickCount64;
            if (!_idleWatchTimer.IsEnabled) _idleWatchTimer.Start();
        }
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        WakeOrb();
        _isDragging = true;
        _movedDuringDrag = false;
        _dragStartDip = GetCursorDip();
        _windowStartLeft = Left;
        _windowStartTop = Top;
        Theme.MotionHelper.AnimateOrbScale(OrbSurface, 0.88, 90);
        OrbRoot.CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        var currentDip = GetCursorDip();
        double dx = currentDip.X - _dragStartDip.X;
        double dy = currentDip.Y - _dragStartDip.Y;

        if (!_movedDuringDrag && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
        {
            _movedDuringDrag = true;
        }

        if (_movedDuringDrag)
        {
            var area = SystemParameters.WorkArea;
            Left = Math.Clamp(_windowStartLeft + dx, area.Left, area.Right - Width);
            Top = Math.Clamp(_windowStartTop + dy, area.Top, area.Bottom - Height);
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        Theme.MotionHelper.AnimateOrbScale(OrbSurface, 1.0, 180);
        OrbRoot.ReleaseMouseCapture();

        if (!_movedDuringDrag)
        {
            _cursorLeftTick = 0;
            if (!_idleWatchTimer.IsEnabled) _idleWatchTimer.Start();
            _onTogglePopup();
            return;
        }

        if (_settingsService.Current.SnapToEdge)
        {
            SnapToNearestEdge();
        }

        _settingsService.Current.OrbLeft = Left;
        _settingsService.Current.OrbTop = Top;
        _settingsService.Save();
        _cursorLeftTick = 0;
        if (!_idleWatchTimer.IsEnabled) _idleWatchTimer.Start();
    }

    private void SnapToNearestEdge()
    {
        var area = SystemParameters.WorkArea;
        double distLeft = Left - area.Left;
        double distRight = area.Right - (Left + Width);
        Left = distLeft <= distRight ? area.Left + 12 : area.Right - Width - 12;
        Top = Math.Clamp(Top, area.Top + 12, area.Bottom - Height - 12);
    }
}
