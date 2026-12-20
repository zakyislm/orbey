using System.Windows.Threading;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;
using WindowsAssistiveTouch.UI.Modals;

namespace WindowsAssistiveTouch.Features.DropShelf;

/// <summary>
/// Lightweight global Windows file-drag detector (Dropover / Yoink style).
/// Watches for active Windows Shell OLE drag sessions (SysDragImage) while LMB is held,
/// firing FileDragStarted / FileDragEnded with zero idle CPU overhead.
/// </summary>
public sealed class GlobalDragMonitor : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly DispatcherTimer _pollTimer;
    private bool _dragActive;

    public event Action? FileDragStarted;
    public event Action? FileDragEnded;

    public GlobalDragMonitor(SettingsService settingsService)
    {
        _settingsService = settingsService;
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        _pollTimer.Tick += OnPollTick;
        _pollTimer.Start();
    }

    private void OnPollTick(object? sender, EventArgs e)
    {
        var s = _settingsService.Current;
        if (!s.EnableAssistiveTouch || !s.DropShelf.Enabled || !s.DropShelf.DragDetector)
        {
            if (_dragActive)
            {
                _dragActive = false;
                FileDragEnded?.Invoke();
            }
            return;
        }

        bool lmbDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;
        if (!lmbDown)
        {
            if (_dragActive)
            {
                _dragActive = false;
                FileDragEnded?.Invoke();
            }
            return;
        }

        if (DropShelfModalWindow.IsInternalDragOut)
        {
            return;
        }

        IntPtr dragWin = NativeMethods.FindWindow("SysDragImage", null);
        bool shellDragging = dragWin != IntPtr.Zero && NativeMethods.IsWindowVisible(dragWin);

        if (shellDragging && !_dragActive)
        {
            _dragActive = true;
            FileDragStarted?.Invoke();
        }
        else if (!shellDragging && _dragActive)
        {
            _dragActive = false;
            FileDragEnded?.Invoke();
        }
    }

    public void Dispose()
    {
        _pollTimer.Stop();
    }
}
