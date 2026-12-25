using System.Windows;
using System.Windows.Threading;
using WindowsAssistiveTouch.Core.Features;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.Clipboard;
using WindowsAssistiveTouch.Features.DropShelf;

namespace WindowsAssistiveTouch.UI.Modals;

public sealed class ModalRouter
{
    private readonly SettingsService _settingsService;
    private readonly FeatureRegistry _registry;
    private readonly ClipboardHistoryService _clipboardService;
    private readonly DropShelfService _dropShelfService;
    private readonly Func<Window> _getAnchor;
    private readonly Func<IntPtr> _getLastExternalHwnd;
    private readonly Action _onBackToPopup;
    private readonly Action _onSettingsChanged;
    private readonly Action<bool> _onRecordingStateChanged;
    private readonly Action _onExitApp;

    private readonly Dictionary<FeatureId, GlassModalWindow> _modals = new();

    public ModalRouter(
        SettingsService settingsService,
        FeatureRegistry registry,
        ClipboardHistoryService clipboardService,
        DropShelfService dropShelfService,
        Func<Window> getAnchor,
        Func<IntPtr> getLastExternalHwnd,
        Action onBackToPopup,
        Action onSettingsChanged,
        Action<bool> onRecordingStateChanged,
        Action onExitApp)
    {
        _settingsService = settingsService;
        _registry = registry;
        _clipboardService = clipboardService;
        _dropShelfService = dropShelfService;
        _getAnchor = getAnchor;
        _getLastExternalHwnd = getLastExternalHwnd;
        _onBackToPopup = onBackToPopup;
        _onSettingsChanged = onSettingsChanged;
        _onRecordingStateChanged = onRecordingStateChanged;
        _onExitApp = onExitApp;
    }

    public void OpenFeature(FeatureId id)
    {
        // Hide other non-PiP modals so the desktop stays clean
        foreach (var (existingId, win) in _modals)
        {
            if (existingId != id && existingId != FeatureId.Lyrics && win.IsVisible)
            {
                win.HideSmooth();
            }
        }

        if (!_modals.TryGetValue(id, out var modal))
        {
            modal = CreateModal(id);
            modal.IsVisibleChanged += (_, _) => SyncActiveState(id, modal.IsVisible && !Equals(modal.Tag, "closing"));
            modal.ClosingStarted += () => SyncActiveState(id, false);
            _modals[id] = modal;
        }

        if (id == FeatureId.Lyrics && modal.IsVisible)
        {
            modal.HideSmooth();
            return;
        }

        if (modal is ClipboardModalWindow clipWin)
        {
            clipWin.CaptureTargetWindow(_getLastExternalHwnd());
        }
        else if (modal is VoiceModalWindow voiceWin)
        {
            voiceWin.CaptureTargetWindow(_getLastExternalHwnd());
        }
        else if (modal is DropShelfModalWindow dropWin)
        {
            dropWin.AutoOpenedByDrag = false;
            dropWin.DroppedDuringAutoOpen = false;
        }

        modal.ShowNearAnchor(_getAnchor());
    }

    public void AutoOpenDropShelfForDrag()
    {
        if (!_settingsService.Current.DropShelf.Enabled || !_settingsService.Current.DropShelf.DragDetector) return;

        if (!_modals.TryGetValue(FeatureId.DropShelf, out var modal))
        {
            modal = CreateModal(FeatureId.DropShelf);
            modal.IsVisibleChanged += (_, _) => SyncActiveState(FeatureId.DropShelf, modal.IsVisible && !Equals(modal.Tag, "closing"));
            modal.ClosingStarted += () => SyncActiveState(FeatureId.DropShelf, false);
            _modals[FeatureId.DropShelf] = modal;
        }

        if (modal.IsVisible) return;

        if (modal is DropShelfModalWindow dropWin)
        {
            dropWin.AutoOpenedByDrag = true;
            dropWin.DroppedDuringAutoOpen = false;
        }

        modal.ShowNearAnchor(_getAnchor(), activate: false);
    }

    public void HandleFileDragEnded()
    {
        if (!_modals.TryGetValue(FeatureId.DropShelf, out var modal) || !modal.IsVisible) return;
        if (modal is not DropShelfModalWindow dropWin || !dropWin.AutoOpenedByDrag) return;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (dropWin.IsVisible && dropWin.AutoOpenedByDrag && !dropWin.DroppedDuringAutoOpen)
            {
                dropWin.AutoOpenedByDrag = false;
                dropWin.HideSmooth();
            }
        };
        timer.Start();
    }

    private void SyncActiveState(FeatureId id, bool isVisible)
    {
        if (_registry.Get(id) is Features.FeatureModuleBase module)
        {
            module.SetActive(isVisible);
        }
    }

    public void HideNonPiPModals()
    {
        foreach (var (id, win) in _modals)
        {
            if (id != FeatureId.Lyrics && win.IsVisible)
            {
                win.HideSmooth();
            }
        }
    }

    public void RefreshThemeAll()
    {
        foreach (var win in _modals.Values)
        {
            win.ApplyGlassTheme();
        }
    }

    public void CloseAll()
    {
        foreach (var win in _modals.Values)
        {
            win.Close();
        }
        _modals.Clear();
    }

    private GlassModalWindow CreateModal(FeatureId id) => id switch
    {
        FeatureId.Settings => new SettingsModalWindow(_settingsService, _registry, _onBackToPopup, _onSettingsChanged, _onExitApp),
        FeatureId.Lyrics => new LyricsPiPWindow(_settingsService, _onBackToPopup),
        FeatureId.Screenshot => new ScreenshotModalWindow(_settingsService, _onBackToPopup, () =>
        {
            if (_getAnchor() is Orb.OrbWindow orb) orb.EnsureTopmost();
        }),
        FeatureId.Clipboard => new ClipboardModalWindow(_settingsService, _clipboardService, _onBackToPopup),
        FeatureId.Performance => new PerformanceModalWindow(_settingsService, _onBackToPopup),
        FeatureId.DropShelf => new DropShelfModalWindow(_settingsService, _dropShelfService, _onBackToPopup),
        FeatureId.VoiceToText => new VoiceModalWindow(_settingsService, _clipboardService, _onBackToPopup),
        FeatureId.ScreenRecord => new ScreenRecordModalWindow(_settingsService, _onBackToPopup, _onRecordingStateChanged),
        FeatureId.Zoom => new ZoomModalWindow(_settingsService, _onBackToPopup),
        _ => new FeatureActionModalWindow(_settingsService, id.ToString(), [], _onBackToPopup)
    };
}
