using System.Windows;
using System.Windows.Media;
using WindowsAssistiveTouch.Core.Features;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;
using WindowsAssistiveTouch.Features;
using WindowsAssistiveTouch.Features.Clipboard;
using WindowsAssistiveTouch.Features.DropShelf;
using WindowsAssistiveTouch.UI.Modals;
using WindowsAssistiveTouch.UI.Orb;
using WindowsAssistiveTouch.UI.Popup;

namespace WindowsAssistiveTouch;

public partial class App : Application
{
    private SettingsService? _settingsService;
    private FeatureRegistry? _registry;
    private ClipboardHistoryService? _clipboardService;
    private DropShelfService? _dropShelfService;
    private GlobalDragMonitor? _dragMonitor;
    private OrbWindow? _orbWindow;
    private PopupWindow? _popupWindow;
    private ModalRouter? _modalRouter;
    private IntPtr _lastExternalHwnd;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, exArgs) =>
        {
            exArgs.Handled = true;
            _orbWindow?.EnsureTopmost();
        };

        _settingsService = new SettingsService();
        ApplyAppThemeResources();
        _clipboardService = new ClipboardHistoryService(_settingsService);
        _clipboardService.Start();
        _dropShelfService = new DropShelfService(_settingsService);

        _registry = FeatureBootstrap.CreateRegistry(_settingsService.Current, OnFeatureOpened);

        _popupWindow = new PopupWindow(_registry, _settingsService);
        _orbWindow = new OrbWindow(_settingsService, TogglePopup);
        _orbWindow.FileDragOverOrb += () => _modalRouter?.AutoOpenDropShelfForDrag();
        _modalRouter = new ModalRouter(
            _settingsService,
            _registry,
            _clipboardService,
            _dropShelfService,
            getAnchor: () => _orbWindow!,
            getLastExternalHwnd: () => _lastExternalHwnd,
            onBackToPopup: ShowPopup,
            onSettingsChanged: () =>
            {
                ApplyAppThemeResources();
                _orbWindow?.ApplySettings();
                _popupWindow?.ApplyTheme();
                _modalRouter?.RefreshThemeAll();
            },
            onRecordingStateChanged: isRecording => _orbWindow?.SetRecordingIndicator(isRecording),
            onExitApp: Shutdown);

        _dragMonitor = new GlobalDragMonitor(_settingsService);
        _dragMonitor.FileDragStarted += () => _modalRouter?.AutoOpenDropShelfForDrag();
        _dragMonitor.FileDragEnded += () => _modalRouter?.HandleFileDragEnded();

        if (_settingsService.Current.EnableAssistiveTouch)
        {
            _orbWindow.Show();
        }
    }

    private void ApplyAppThemeResources()
    {
        if (_settingsService is null) return;
        bool isLight = ThemeHelper.ResolveIsLight(_settingsService.Current, backdropIsBright: false);
        Resources["ScrollThumbBrush"] = new SolidColorBrush(
            isLight ? Color.FromArgb(0x38, 0x11, 0x11, 0x16) : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        Resources["ScrollThumbHoverBrush"] = new SolidColorBrush(
            isLight ? Color.FromArgb(0x66, 0x11, 0x11, 0x16) : Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF));
    }

    private void TogglePopup()
    {
        if (_popupWindow is null || _orbWindow is null) return;

        // Remember whichever external window was focused before clicking our Orb (for auto-paste / voice)
        var fg = NativeMethods.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
            if (pid != (uint)Environment.ProcessId)
            {
                _lastExternalHwnd = fg;
            }
        }

        if (_popupWindow.IsEffectivelyOpen)
        {
            _popupWindow.HideSmooth();
        }
        else if (Environment.TickCount64 - _popupWindow.LastClosedTick < 280)
        {
            return;
        }
        else
        {
            ShowPopup();
        }
    }

    private void ShowPopup()
    {
        if (_popupWindow is null || _orbWindow is null) return;
        _modalRouter?.HideNonPiPModals();
        _popupWindow.ShowNearOrb(_orbWindow);
    }

    private void OnFeatureOpened(IFeatureModule module)
    {
        _modalRouter?.OpenFeature(module.Id);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _dragMonitor?.Dispose();
        _modalRouter?.CloseAll();
        _clipboardService?.Dispose();
        _dropShelfService?.Dispose();
        _registry?.StopAll();
        _settingsService?.Save();
        base.OnExit(e);
    }
}
