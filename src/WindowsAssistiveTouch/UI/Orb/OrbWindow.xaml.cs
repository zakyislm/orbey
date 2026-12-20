using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;

namespace WindowsAssistiveTouch.UI.Orb;

public partial class OrbWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly Action _onTogglePopup;
    private readonly DispatcherTimer _idleTimer;
    private readonly DispatcherTimer _recBlinkTimer;
    private bool _isRecording;
    private bool _recBlinkHigh = true;

    private bool _isDragging;
    private bool _movedDuringDrag;
    private Point _dragStartDip;
    private double _windowStartLeft;
    private double _windowStartTop;

    public event Action? FileDragOverOrb;

    public OrbWindow(SettingsService settingsService, Action onTogglePopup)
    {
        InitializeComponent();
        _settingsService = settingsService;
        _onTogglePopup = onTogglePopup;
        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && !Modals.DropShelfModalWindow.IsInternalDragOut)
            {
                e.Effects = DragDropEffects.Copy;
                FileDragOverOrb?.Invoke();
            }
            e.Handled = true;
        };

        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _idleTimer.Tick += (_, _) =>
        {
            _idleTimer.Stop();
            if (!_isRecording) Opacity = _settingsService.Current.IdleOpacity;
        };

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
            _idleTimer.Stop();
            Opacity = 0.96;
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
            _idleTimer.Start();
        }
    }

    public void EnsureTopmost()
    {
        if (_settingsService.Current.EnableAssistiveTouch && !IsVisible)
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

        var workArea = SystemParameters.WorkArea;
        double startLeft = s.OrbLeft >= 0 ? s.OrbLeft : workArea.Right - Width - 24;
        double startTop = s.OrbTop >= 0 ? s.OrbTop : workArea.Bottom - Height - 96;
        Left = Math.Clamp(startLeft, workArea.Left, workArea.Right - Width);
        Top = Math.Clamp(startTop, workArea.Top, workArea.Bottom - Height);
        Opacity = s.IdleOpacity;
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

    private void OnMouseEnter(object sender, MouseEventArgs e)
    {
        _idleTimer.Stop();
        Opacity = 0.96;
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isDragging) _idleTimer.Start();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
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
        _idleTimer.Start();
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
