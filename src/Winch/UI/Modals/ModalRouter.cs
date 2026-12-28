using System.Windows;
using System.Windows.Threading;
using Winch.Core.Features;
using Winch.Core.Settings;
using Winch.Features.Clipboard;
using Winch.Features.Dropper;

namespace Winch.UI.Modals;

public sealed class ModalRouter
{
    private readonly SettingsService _settingsService;
    private readonly FeatureRegistry _registry;
    private readonly ClipboardHistoryService _clipboardService;
    private readonly DropperService _dropperService;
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
        DropperService dropperService,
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
        _dropperService = dropperService;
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
        else if (modal is DropperModalWindow dropWin)
        {
            dropWin.AutoOpenedByDrag = false;
            dropWin.DroppedDuringAutoOpen = false;
        }

        modal.ShowNearAnchor(_getAnchor());
    }

    public void AutoOpenDropperForDrag()
    {
        if (!_settingsService.Current.Dropper.Enabled || !_settingsService.Current.Dropper.DragDetector) return;

        if (!_modals.TryGetValue(FeatureId.Dropper, out var modal))
        {
            modal = CreateModal(FeatureId.Dropper);
            modal.IsVisibleChanged += (_, _) => SyncActiveState(FeatureId.Dropper, modal.IsVisible && !Equals(modal.Tag, "closing"));
            modal.ClosingStarted += () => SyncActiveState(FeatureId.Dropper, false);
            _modals[FeatureId.Dropper] = modal;
        }

        if (modal.IsVisible) return;

        if (modal is DropperModalWindow dropWin)
        {
            dropWin.AutoOpenedByDrag = true;
            dropWin.DroppedDuringAutoOpen = false;
        }

        modal.ShowNearAnchor(_getAnchor(), activate: false);
    }

    public void HandleDropOnOrb(IDataObject data)
    {
        if (!_settingsService.Current.Dropper.Enabled) return;

        if (!_modals.TryGetValue(FeatureId.Dropper, out var modal))
        {
            modal = CreateModal(FeatureId.Dropper);
            modal.IsVisibleChanged += (_, _) => SyncActiveState(FeatureId.Dropper, modal.IsVisible && !Equals(modal.Tag, "closing"));
            modal.ClosingStarted += () => SyncActiveState(FeatureId.Dropper, false);
            _modals[FeatureId.Dropper] = modal;
        }

        if (modal is DropperModalWindow dropWin)
        {
            dropWin.AcceptExternalDrop(data);
            if (!dropWin.IsVisible)
            {
                dropWin.AutoOpenedByDrag = false;
                dropWin.ShowNearAnchor(_getAnchor(), activate: false);
            }
        }
    }

    public void HandleFileDragEnded()
    {
        if (!_modals.TryGetValue(FeatureId.Dropper, out var modal) || !modal.IsVisible) return;
        if (modal is not DropperModalWindow dropWin || !dropWin.AutoOpenedByDrag) return;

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
        FeatureId.Settings => new SettingsModalWindow(
            _settingsService,
            _registry,
            _onBackToPopup,
            _onSettingsChanged,
            _onExitApp,
            onClearClipboard: () => _clipboardService.Clear(),
            onClearDropper: () => _dropperService.Clear()),
        FeatureId.Lyrics => new LyricsPiPWindow(_settingsService, _onBackToPopup),
        FeatureId.Screenshot => new ScreenshotModalWindow(_settingsService, _onBackToPopup, RestoreOrbTopmost),
        FeatureId.Clipboard => new ClipboardModalWindow(
            _settingsService,
            _clipboardService,
            _onBackToPopup,
            _dropperService,
            onOpenPreview: bmp =>
            {
                var editor = new ScreenshotEditorWindow(_settingsService.Current, bmp, RestoreOrbTopmost, showDimensions: true);
                editor.Show();
                editor.Activate();
            }),
        FeatureId.Performance => new PerformanceModalWindow(_settingsService, _onBackToPopup),
        FeatureId.Dropper => new DropperModalWindow(_settingsService, _dropperService, _onBackToPopup),
        FeatureId.VoiceToText => new VoiceModalWindow(_settingsService, _clipboardService, _onBackToPopup),
        FeatureId.ScreenRecord => new ScreenRecordModalWindow(_settingsService, _onBackToPopup, _onRecordingStateChanged),
        FeatureId.Zoom => new ZoomModalWindow(_settingsService, _onBackToPopup),
        _ => new FeatureActionModalWindow(_settingsService, id.ToString(), [], _onBackToPopup)
    };

    private void RestoreOrbTopmost()
    {
        if (_getAnchor() is Orb.OrbWindow orb) orb.EnsureTopmost();
    }
}
