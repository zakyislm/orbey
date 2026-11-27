using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;
using WindowsAssistiveTouch.Storage;

namespace WindowsAssistiveTouch.Features.Clipboard;

public enum ClipboardEntryKind { Text, Files }

public sealed class ClipboardEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ClipboardEntryKind Kind { get; set; } = ClipboardEntryKind.Text;
    public string Text { get; set; } = string.Empty;
    public List<string> FilePaths { get; set; } = [];
    public DateTime Timestamp { get; set; } = DateTime.Now;

    public string Preview => Kind == ClipboardEntryKind.Files
        ? (FilePaths.Count == 1 ? Path.GetFileName(FilePaths[0]) : $"{FilePaths.Count} files ({Path.GetFileName(FilePaths[0])}, …)")
        : Text.Replace("\r\n", " ").Replace('\n', ' ').Trim();
}

/// <summary>
/// Real-time Win32 clipboard history listener with JSON persistence and safe auto-paste.
/// </summary>
public sealed class ClipboardHistoryService : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const byte VK_CONTROL = 0x11;
    private const byte VK_V = 0x56;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private readonly SettingsService _settingsService;
    private readonly JsonFileStore _store = new();
    private readonly string _historyPath;
    private readonly List<ClipboardEntry> _entries = [];
    private HwndSource? _hwndSource;
    private bool _suppressNextUpdate;
    private bool _disposed;

    public IReadOnlyList<ClipboardEntry> Entries => _entries;
    public event Action? HistoryChanged;

    public ClipboardHistoryService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        _historyPath = Path.Combine(AppPaths.RootDir, "clipboard_history.json");

        if (_settingsService.Current.Clipboard.KeepAfterShutdown)
        {
            var saved = _store.LoadOrDefault<List<ClipboardEntry>>(_historyPath);
            _entries.AddRange(saved.Take(_settingsService.Current.Clipboard.HistoryLimit));
        }
    }

    public void Start()
    {
        if (_hwndSource is not null) return;

        var parameters = new HwndSourceParameters("WAT_ClipboardListener")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
        NativeMethods.AddClipboardFormatListener(_hwndSource.Handle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            OnClipboardUpdated();
        }
        return IntPtr.Zero;
    }

    private void OnClipboardUpdated()
    {
        if (_suppressNextUpdate)
        {
            _suppressNextUpdate = false;
            return;
        }

        var cfg = _settingsService.Current.Clipboard;
        if (!cfg.Enabled) return;

        try
        {
            if (System.Windows.Clipboard.ContainsText())
            {
                string text = System.Windows.Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(text)) return;

                _entries.RemoveAll(e => e.Kind == ClipboardEntryKind.Text && e.Text == text);
                _entries.Insert(0, new ClipboardEntry { Kind = ClipboardEntryKind.Text, Text = text, Timestamp = DateTime.Now });
                TrimAndSave();
            }
            else if (System.Windows.Clipboard.ContainsFileDropList())
            {
                var files = System.Windows.Clipboard.GetFileDropList();
                var accepted = new List<string>();
                long maxBytes = cfg.MaxFileSizeMb * 1024L * 1024L;

                foreach (string? f in files)
                {
                    if (string.IsNullOrWhiteSpace(f) || !File.Exists(f)) continue;
                    var fi = new FileInfo(f);
                    if (fi.Length <= maxBytes) accepted.Add(f);
                }

                if (accepted.Count > 0)
                {
                    _entries.Insert(0, new ClipboardEntry
                    {
                        Kind = ClipboardEntryKind.Files,
                        FilePaths = accepted,
                        Timestamp = DateTime.Now
                    });
                    TrimAndSave();
                }
            }
        }
        catch
        {
            // Clipboard may be briefly locked by another process
        }
    }

    public void Remove(string id)
    {
        if (_entries.RemoveAll(e => e.Id == id) > 0)
        {
            Save();
            HistoryChanged?.Invoke();
        }
    }

    public void Clear()
    {
        _entries.Clear();
        Save();
        HistoryChanged?.Invoke();
    }

    public async Task PasteTextAsync(string text, IntPtr targetHwnd)
    {
        _suppressNextUpdate = true;
        try { System.Windows.Clipboard.SetText(text); }
        catch { _suppressNextUpdate = false; return; }

        await SendPasteToWindowAsync(targetHwnd);
    }

    public async Task PasteEntryAsync(ClipboardEntry entry, IntPtr targetHwnd)
    {
        _suppressNextUpdate = true;
        try
        {
            if (entry.Kind == ClipboardEntryKind.Text)
            {
                System.Windows.Clipboard.SetText(entry.Text);
            }
            else if (entry.FilePaths.Count > 0)
            {
                var col = new StringCollection();
                foreach (var p in entry.FilePaths.Where(File.Exists)) col.Add(p);
                if (col.Count == 0) { _suppressNextUpdate = false; return; }
                System.Windows.Clipboard.SetFileDropList(col);
            }
        }
        catch
        {
            _suppressNextUpdate = false;
            return;
        }

        await SendPasteToWindowAsync(targetHwnd);
    }

    private static async Task SendPasteToWindowAsync(IntPtr targetHwnd)
    {
        if (targetHwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(targetHwnd);
        }
        await Task.Delay(90);

        NativeMethods.keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(VK_V, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(VK_V, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        NativeMethods.keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private void TrimAndSave()
    {
        int limit = Math.Max(1, _settingsService.Current.Clipboard.HistoryLimit);
        while (_entries.Count > limit)
        {
            _entries.RemoveAt(_entries.Count - 1);
        }
        Save();
        HistoryChanged?.Invoke();
    }

    private void Save()
    {
        if (_settingsService.Current.Clipboard.KeepAfterShutdown)
        {
            _store.Save(_historyPath, _entries);
        }
        else if (File.Exists(_historyPath))
        {
            try { File.Delete(_historyPath); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwndSource is not null)
        {
            NativeMethods.RemoveClipboardFormatListener(_hwndSource.Handle);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
        if (!_settingsService.Current.Clipboard.KeepAfterShutdown && File.Exists(_historyPath))
        {
            try { File.Delete(_historyPath); } catch { }
        }
    }
}
