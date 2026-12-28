using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Winch.Core.Settings;
using Winch.Core.Win32;
using Winch.Storage;

namespace Winch.Features.Clipboard;

public enum ClipboardEntryKind { Text, Files, Image }

public sealed class ClipboardEntry
{
    private static readonly Regex HexRegex = new(@"^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{3})$", RegexOptions.Compiled);

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ClipboardEntryKind Kind { get; set; } = ClipboardEntryKind.Text;
    public string Text { get; set; } = string.Empty;
    public List<string> FilePaths { get; set; } = [];
    public long TotalBytes { get; set; }
    public bool SingleIsDirectory { get; set; }
    public int FolderItemCount { get; set; } = -1;
    public string ImagePath { get; set; } = string.Empty;
    public string ImageHash { get; set; } = string.Empty;
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public bool IsPinned { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.Now;

    public bool IsMultiFile => Kind == ClipboardEntryKind.Files && FilePaths.Count > 1;

    public bool IsHexColor => Kind == ClipboardEntryKind.Text && HexRegex.IsMatch(Text.Trim());

    public bool IsLink => Kind == ClipboardEntryKind.Text &&
        Uri.TryCreate(Text.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    public string Preview => Kind switch
    {
        ClipboardEntryKind.Image => FormatImageDisplayName(ImagePath),
        ClipboardEntryKind.Files => FilePaths.Count == 0
            ? "Files"
            : FilePaths.Count == 1
                ? GetDisplayFileName(FilePaths[0])
                : $"{GetDisplayFileName(FilePaths[0])} + {FilePaths.Count - 1} more",
        _ => Text.Replace("\r\n", " ").Replace('\n', ' ').Trim()
    };

    public static string GetDisplayFileName(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Item";
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? path : name;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return string.Empty;
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{(bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture)} KB";
        if (bytes < 1024L * 1024L * 1024L) return $"{(bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture)} MB";
        return $"{(bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture)} GB";
    }

    private static string FormatImageDisplayName(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Image";
        string name = Path.GetFileName(path);
        // Strip internal 8-char hex dedup prefix (e.g. "6a7f2179_Winch_...")
        return name.Length > 9 && name[8] == '_' ? name[9..] : name;
    }

    public string FormatRelativeAge()
    {
        var diff = DateTime.Now - Timestamp;
        if (diff.TotalSeconds < 50) return "Now";
        if (diff.TotalMinutes < 60) return $"{(int)Math.Max(1, diff.TotalMinutes)}m";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}h";
        return $"{(int)diff.TotalDays}d";
    }

    public string MetaLine
    {
        get
        {
            string age = FormatRelativeAge();
            string typePart = Kind switch
            {
                ClipboardEntryKind.Image => ImageWidth > 0 && ImageHeight > 0
                    ? $"{ImageWidth} \u00D7 {ImageHeight}"
                    : "Image",
                ClipboardEntryKind.Files => FormatFilesMeta(),
                _ when IsHexColor => "Color",
                _ when IsLink => "Link",
                _ => "Text"
            };
            return IsPinned ? $"Pinned \u00B7 {typePart} \u00B7 {age}" : $"{typePart} \u00B7 {age}";
        }
    }

    private string FormatFilesMeta()
    {
        if (FilePaths.Count == 0) return "Files";

        if (FilePaths.Count == 1)
        {
            string first = FilePaths[0];
            bool isDir = SingleIsDirectory || Directory.Exists(first);
            if (isDir)
            {
                if (FolderItemCount >= 0)
                {
                    string noun = FolderItemCount == 1 ? "item" : "items";
                    return $"Folder \u00B7 {FolderItemCount} {noun}";
                }
                return "Folder";
            }

            string ext = Path.GetExtension(first).TrimStart('.').ToUpperInvariant();
            string label = string.IsNullOrEmpty(ext) ? "File" : ext;
            string size = FormatBytes(TotalBytes);
            return string.IsNullOrEmpty(size) ? label : $"{label} \u00B7 {size}";
        }

        int dirCount = FilePaths.Count(Directory.Exists);
        string groupLabel = dirCount == FilePaths.Count
            ? $"{FilePaths.Count} folders"
            : (dirCount > 0 ? $"{FilePaths.Count} items" : $"{FilePaths.Count} files");
        string totalSize = FormatBytes(TotalBytes);
        return string.IsNullOrEmpty(totalSize) ? groupLabel : $"{groupLabel} \u00B7 {totalSize}";
    }

    public bool TryParseColor(out Color color)
    {
        color = Colors.Transparent;
        if (!IsHexColor) return false;
        string raw = Text.Trim()[1..];
        if (raw.Length == 3)
        {
            raw = $"{raw[0]}{raw[0]}{raw[1]}{raw[1]}{raw[2]}{raw[2]}";
        }
        try
        {
            byte r = Convert.ToByte(raw[0..2], 16);
            byte g = Convert.ToByte(raw[2..4], 16);
            byte b = Convert.ToByte(raw[4..6], 16);
            color = Color.FromRgb(r, g, b);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Real-time Win32 clipboard history listener supporting Text, Images, and Files with pinning and safe paste.
/// </summary>
public sealed class ClipboardHistoryService : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const byte VK_CONTROL = 0x11;
    private const byte VK_V = 0x56;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private static readonly uint CfCodeFileList = NativeMethods.RegisterClipboardFormat("code/file-list");
    private static readonly uint CfTextUriList = NativeMethods.RegisterClipboardFormat("text/uri-list");
    private static readonly uint CfFileNameW = NativeMethods.RegisterClipboardFormat("FileNameW");
    private static readonly uint CfFileNameA = NativeMethods.RegisterClipboardFormat("FileName");
    private static readonly uint CfShellIdList = NativeMethods.RegisterClipboardFormat("Shell IDList Array");
    private static readonly uint CfChromiumCustom = NativeMethods.RegisterClipboardFormat("Chromium Web Custom MIME Data Format");
    private static readonly uint CfUniformUrlW = NativeMethods.RegisterClipboardFormat("UniformResourceLocatorW");

    private readonly SettingsService _settingsService;
    private readonly JsonFileStore _store = new();
    private readonly string _historyPath;
    private readonly List<ClipboardEntry> _entries = [];
    private HwndSource? _hwndSource;
    private long _suppressUntilTick;
    private CancellationTokenSource? _captureCts;
    private bool _disposed;

    private enum CaptureOutcome { Captured, Empty, Busy }

    public IReadOnlyList<ClipboardEntry> Entries => _entries;
    public event Action? HistoryChanged;

    public ClipboardHistoryService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        _historyPath = Path.Combine(AppPaths.RootDir, "clipboard_history.json");
        Directory.CreateDirectory(AppPaths.ClipboardImagesDir);

        if (_settingsService.Current.Clipboard.KeepAfterShutdown)
        {
            var saved = _store.LoadOrDefault<List<ClipboardEntry>>(_historyPath);
            foreach (var entry in saved)
            {
                if (entry.Kind == ClipboardEntryKind.Image && !File.Exists(entry.ImagePath)) continue;
                _entries.Add(entry);
            }
            SortEntries();
        }
    }

    public void Start()
    {
        if (_hwndSource is not null) return;

        var parameters = new HwndSourceParameters("Winch_ClipboardListener")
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
            if (Environment.TickCount64 < _suppressUntilTick) return IntPtr.Zero;
            ScheduleClipboardRead();
        }
        return IntPtr.Zero;
    }

    private void ScheduleClipboardRead()
    {
        if (_disposed || !_settingsService.Current.Clipboard.Enabled) return;

        _captureCts?.Cancel();
        _captureCts?.Dispose();
        var cts = new CancellationTokenSource();
        _captureCts = cts;
        _ = ReadClipboardWithRetryAsync(cts.Token);
    }

    private async Task ReadClipboardWithRetryAsync(CancellationToken ct)
    {
        // Explorer uses OLE delayed rendering and may briefly hold the clipboard lock when WM_CLIPBOARDUPDATE fires.
        int[] delaysMs = [35, 65, 110, 180, 260];
        for (int attempt = 0; attempt < delaysMs.Length; attempt++)
        {
            try { await Task.Delay(delaysMs[attempt], ct); }
            catch (OperationCanceledException) { return; }

            if (_disposed || ct.IsCancellationRequested || Environment.TickCount64 < _suppressUntilTick) return;

            var outcome = TryCaptureClipboardOnce();
            if (outcome == CaptureOutcome.Captured) return;
            if (outcome == CaptureOutcome.Empty && attempt >= 1) return;
        }
    }

    private CaptureOutcome TryCaptureClipboardOnce()
    {
        var cfg = _settingsService.Current.Clipboard;
        if (!cfg.Enabled) return CaptureOutcome.Empty;

        // 1) Direct Win32 file/folder formats first:
        //    CF_HDROP (Windows Explorer) + code/file-list (VS Code / Antigravity / Cursor) + text/uri-list + FileNameW
        var (hdropOk, hdropBusy, droppedPaths) = TryReadFilePathsWin32(_hwndSource?.Handle ?? IntPtr.Zero);
        if (hdropBusy) return CaptureOutcome.Busy;
        if (hdropOk && droppedPaths.Count > 0)
        {
            return RecordFilePaths(droppedPaths, cfg) ? CaptureOutcome.Captured : CaptureOutcome.Empty;
        }

        try
        {
            if (System.Windows.Clipboard.ContainsFileDropList())
            {
                var files = System.Windows.Clipboard.GetFileDropList();
                var paths = new List<string>(files.Count);
                foreach (string? f in files)
                {
                    if (!string.IsNullOrWhiteSpace(f)) paths.Add(f);
                }
                if (paths.Count > 0)
                {
                    return RecordFilePaths(paths, cfg) ? CaptureOutcome.Captured : CaptureOutcome.Empty;
                }
                return CaptureOutcome.Empty;
            }

            if (System.Windows.Clipboard.ContainsData("PNG"))
            {
                try
                {
                    if (System.Windows.Clipboard.GetData("PNG") is MemoryStream pngStream && pngStream.Length > 0)
                    {
                        byte[] pngBytes = pngStream.ToArray();
                        using var checkMs = new MemoryStream(pngBytes);
                        var decoder = BitmapDecoder.Create(checkMs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        if (decoder.Frames.Count > 0 && decoder.Frames[0].PixelWidth > 0 && decoder.Frames[0].PixelHeight > 0)
                        {
                            RecordCapturedImage(decoder.Frames[0], pngBytes);
                            return CaptureOutcome.Captured;
                        }
                    }
                }
                catch { }
            }

            if (System.Windows.Clipboard.ContainsImage())
            {
                var bmp = System.Windows.Clipboard.GetImage();
                if (bmp is not null && bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
                {
                    RecordCapturedImage(bmp, originalPngBytes: null);
                    return CaptureOutcome.Captured;
                }
                return CaptureOutcome.Empty;
            }

            if (System.Windows.Clipboard.ContainsText())
            {
                string text = System.Windows.Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(text)) return CaptureOutcome.Empty;

                var existing = _entries.FirstOrDefault(e => e.Kind == ClipboardEntryKind.Text && e.Text == text);
                bool wasPinned = existing?.IsPinned ?? false;
                if (existing is not null) _entries.Remove(existing);

                _entries.Insert(0, new ClipboardEntry
                {
                    Kind = ClipboardEntryKind.Text,
                    Text = text,
                    IsPinned = wasPinned,
                    Timestamp = DateTime.Now
                });
                TrimAndSave();
                return CaptureOutcome.Captured;
            }

            return CaptureOutcome.Empty;
        }
        catch (COMException)
        {
            return CaptureOutcome.Busy;
        }
        catch
        {
            return CaptureOutcome.Busy;
        }
    }

    private static (bool HasFiles, bool Busy, List<string> Paths) TryReadFilePathsWin32(IntPtr ownerHwnd)
    {
        var paths = new List<string>();
        bool hasHdrop = NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_HDROP);
        bool hasCodeList = CfCodeFileList != 0 && NativeMethods.IsClipboardFormatAvailable(CfCodeFileList);
        bool hasUriList = CfTextUriList != 0 && NativeMethods.IsClipboardFormatAvailable(CfTextUriList);
        bool hasFileNameW = CfFileNameW != 0 && NativeMethods.IsClipboardFormatAvailable(CfFileNameW);
        bool hasFileNameA = CfFileNameA != 0 && NativeMethods.IsClipboardFormatAvailable(CfFileNameA);
        bool hasShellIdList = CfShellIdList != 0 && NativeMethods.IsClipboardFormatAvailable(CfShellIdList);
        bool hasChromiumCustom = CfChromiumCustom != 0 && NativeMethods.IsClipboardFormatAvailable(CfChromiumCustom);
        bool hasUniformUrlW = CfUniformUrlW != 0 && NativeMethods.IsClipboardFormatAvailable(CfUniformUrlW);

        if (!NativeMethods.OpenClipboard(ownerHwnd))
        {
            return (false, true, paths);
        }

        try
        {
            // A) Standard Windows Explorer / Desktop / JetBrains / 7-Zip / Total Commander CF_HDROP
            if (hasHdrop)
            {
                IntPtr hDrop = NativeMethods.GetClipboardData(NativeMethods.CF_HDROP);
                if (hDrop != IntPtr.Zero)
                {
                    uint count = NativeMethods.DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
                    for (uint i = 0; i < count; i++)
                    {
                        uint needed = NativeMethods.DragQueryFile(hDrop, i, null, 0);
                        if (needed == 0) continue;
                        var sb = new StringBuilder((int)needed + 2);
                        if (NativeMethods.DragQueryFile(hDrop, i, sb, (uint)sb.Capacity) > 0)
                        {
                            string p = sb.ToString();
                            if (!string.IsNullOrWhiteSpace(p)) paths.Add(p);
                        }
                    }
                }
                if (paths.Count > 0) return (true, false, paths);
            }

            // B) Windows Shell virtual views / Search / Quick Access / OneDrive ("Shell IDList Array")
            if (hasShellIdList)
            {
                TryReadShellIdList(paths);
                if (paths.Count > 0) return (true, false, paths);
            }

            // C) VS Code / Antigravity / Cursor / Windsurf ("code/file-list")
            if (hasCodeList)
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfCodeFileList);
                if (raw is { Length: > 0 })
                {
                    ParseUriOrPathList(Encoding.UTF8.GetString(raw).TrimEnd('\0'), paths);
                }
                if (paths.Count > 0) return (true, false, paths);
            }

            // D) Cross-platform URI list ("text/uri-list")
            if (hasUriList)
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfTextUriList);
                if (raw is { Length: > 0 })
                {
                    ParseUriOrPathList(Encoding.UTF8.GetString(raw).TrimEnd('\0'), paths);
                }
                if (paths.Count > 0) return (true, false, paths);
            }

            // E) Chromium / Electron Web Custom MIME Pickle (web IDEs, Electron apps, browsers)
            if (hasChromiumCustom)
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfChromiumCustom);
                if (raw is { Length: >= 8 })
                {
                    ParseChromiumCustomMimeData(raw, paths);
                }
                if (paths.Count > 0) return (true, false, paths);
            }

            // F) Single-file OLE "FileNameW" (UTF-16LE) and "FileName" (ANSI)
            if (hasFileNameW)
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfFileNameW);
                if (raw is { Length: >= 2 })
                {
                    string rawStr = Encoding.Unicode.GetString(raw);
                    int nul = rawStr.IndexOf('\0');
                    string p = (nul >= 0 ? rawStr[..nul] : rawStr).Trim();
                    if (!string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p))) paths.Add(p);
                }
                if (paths.Count > 0) return (true, false, paths);
            }

            if (hasFileNameA)
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfFileNameA);
                if (raw is { Length: >= 1 })
                {
                    string rawStr = Encoding.Default.GetString(raw);
                    int nul = rawStr.IndexOf('\0');
                    string p = (nul >= 0 ? rawStr[..nul] : rawStr).Trim();
                    if (!string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p))) paths.Add(p);
                }
                if (paths.Count > 0) return (true, false, paths);
            }

            // G) file:// URL in UniformResourceLocatorW
            if (hasUniformUrlW)
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfUniformUrlW);
                if (raw is { Length: >= 2 })
                {
                    string rawStr = Encoding.Unicode.GetString(raw);
                    int nul = rawStr.IndexOf('\0');
                    string url = (nul >= 0 ? rawStr[..nul] : rawStr).Trim();
                    if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                    {
                        ParseUriOrPathList(url, paths);
                    }
                }
                if (paths.Count > 0) return (true, false, paths);
            }

            // H) Generic fallback: scan custom registered formats (covers any fork/app using "*/file-list" or "*uri-list*")
            uint fmt = 0;
            var nameBuf = new StringBuilder(128);
            while ((fmt = NativeMethods.EnumClipboardFormats(fmt)) != 0)
            {
                if (fmt < 0xC000) continue; // Only custom registered formats
                nameBuf.Clear();
                if (NativeMethods.GetClipboardFormatName(fmt, nameBuf, nameBuf.Capacity) <= 0) continue;
                string fmtName = nameBuf.ToString();
                if (fmtName.Contains("file-list", StringComparison.OrdinalIgnoreCase) ||
                    fmtName.Contains("uri-list", StringComparison.OrdinalIgnoreCase))
                {
                    byte[]? raw = ReadClipboardHGlobalBytes(fmt);
                    if (raw is { Length: > 0 })
                    {
                        ParseUriOrPathList(Encoding.UTF8.GetString(raw).TrimEnd('\0'), paths);
                        if (paths.Count > 0) return (true, false, paths);
                    }
                }
            }

            return (false, false, paths);
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    private static void TryReadShellIdList(List<string> target)
    {
        IntPtr hMem = NativeMethods.GetClipboardData(CfShellIdList);
        if (hMem == IntPtr.Zero) return;

        ulong size = NativeMethods.GlobalSize(hMem).ToUInt64();
        if (size < 12 || size > 4 * 1024 * 1024) return;

        IntPtr ptr = NativeMethods.GlobalLock(hMem);
        if (ptr == IntPtr.Zero) return;
        try
        {
            int count = Marshal.ReadInt32(ptr, 0);
            if (count <= 0 || count > 2048 || (ulong)(8 + count * 4) > size) return;

            int parentOffset = Marshal.ReadInt32(ptr, 4);
            if (parentOffset <= 0 || (ulong)parentOffset >= size) return;
            IntPtr parentPidl = IntPtr.Add(ptr, parentOffset);

            var sb = new StringBuilder(1024);
            for (int i = 1; i <= count; i++)
            {
                int itemOffset = Marshal.ReadInt32(ptr, 4 + (i * 4));
                if (itemOffset <= 0 || (ulong)itemOffset >= size) continue;

                IntPtr childPidl = IntPtr.Add(ptr, itemOffset);
                IntPtr fullPidl = NativeMethods.ILCombine(parentPidl, childPidl);
                if (fullPidl == IntPtr.Zero) continue;
                try
                {
                    sb.Clear();
                    if (NativeMethods.SHGetPathFromIDListW(fullPidl, sb))
                    {
                        string p = sb.ToString();
                        if (!string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
                        {
                            target.Add(p);
                        }
                    }
                }
                finally
                {
                    NativeMethods.ILFree(fullPidl);
                }
            }
        }
        catch { }
        finally
        {
            NativeMethods.GlobalUnlock(hMem);
        }
    }

    private static void ParseChromiumCustomMimeData(byte[] raw, List<string> target)
    {
        try
        {
            if (raw.Length < 8) return;
            uint pairCount = BitConverter.ToUInt32(raw, 4);
            if (pairCount == 0 || pairCount > 64) return;

            int pos = 8;
            for (uint i = 0; i < pairCount; i++)
            {
                string? mime = ReadChromiumPickleString16(raw, ref pos);
                string? val = ReadChromiumPickleString16(raw, ref pos);
                if (mime is null || val is null) break;

                if (mime.Contains("file-list", StringComparison.OrdinalIgnoreCase) ||
                    mime.Contains("uri-list", StringComparison.OrdinalIgnoreCase) ||
                    val.Contains("file://", StringComparison.OrdinalIgnoreCase))
                {
                    ParseUriOrPathList(val, target);
                }
            }
        }
        catch { }
    }

    private static string? ReadChromiumPickleString16(byte[] buf, ref int pos)
    {
        if (pos + 4 > buf.Length) return null;
        int charLen = BitConverter.ToInt32(buf, pos);
        pos += 4;
        if (charLen < 0 || charLen > 500_000) return null;

        int byteLen = charLen * 2;
        if (pos + byteLen > buf.Length) return null;

        string s = Encoding.Unicode.GetString(buf, pos, byteLen);
        pos += (byteLen + 3) & ~3;
        return s;
    }

    private static byte[]? ReadClipboardHGlobalBytes(uint formatId)
    {
        IntPtr hMem = NativeMethods.GetClipboardData(formatId);
        if (hMem == IntPtr.Zero) return null;

        ulong size = NativeMethods.GlobalSize(hMem).ToUInt64();
        if (size == 0 || size > 4 * 1024 * 1024) return null;

        IntPtr ptr = NativeMethods.GlobalLock(hMem);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var buf = new byte[(int)size];
            Marshal.Copy(ptr, buf, 0, buf.Length);
            return buf;
        }
        finally
        {
            NativeMethods.GlobalUnlock(hMem);
        }
    }

    private static void ParseUriOrPathList(string text, List<string> target)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        // Support both newline-separated URIs (VS Code native) and JSON string arrays
        string cleaned = text.Trim();
        IEnumerable<string> rawTokens = cleaned.StartsWith('[') && cleaned.EndsWith(']')
            ? cleaned[1..^1].Split(',', StringSplitOptions.RemoveEmptyEntries)
            : cleaned.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (string rawLine in rawTokens)
        {
            string line = rawLine.Trim().Trim('"', '\'', '\0');
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;

            string? resolved = TryConvertFileUriToWindowsPath(line);
            if (!string.IsNullOrWhiteSpace(resolved) && (File.Exists(resolved) || Directory.Exists(resolved)))
            {
                target.Add(resolved);
            }
        }
    }

    private static string? TryConvertFileUriToWindowsPath(string raw)
    {
        if (raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            string body = raw[7..];
            bool isLocal = body.StartsWith('/');
            string decoded = Uri.UnescapeDataString(body);
            if (isLocal)
            {
                // Strip leading '/' before Windows drive letter (e.g. "/c:/foo" -> "c:/foo")
                if (decoded.Length >= 3 && decoded[0] == '/' && char.IsLetter(decoded[1]) && decoded[2] == ':')
                {
                    decoded = decoded[1..];
                }
                string winPath = decoded.Replace('/', '\\');
                try { return Path.GetFullPath(winPath); } catch { return winPath; }
            }
            else
            {
                // UNC path: file://server/share/file -> \\server\share\file
                return @"\\" + decoded.Replace('/', '\\');
            }
        }

        // Plain absolute Windows path fallback
        if (raw.Length >= 3 && char.IsLetter(raw[0]) && raw[1] == ':' && (raw[2] == '\\' || raw[2] == '/'))
        {
            try { return Path.GetFullPath(raw); } catch { return raw; }
        }
        return null;
    }

    private void RecordCapturedImage(BitmapSource bmp, byte[]? originalPngBytes)
    {
        int w = bmp.PixelWidth;
        int h = bmp.PixelHeight;
        string hash = ComputeImagePixelHash(bmp);
        var now = DateTime.Now;

        // Deduplicate Win+Shift+S double WM_CLIPBOARDUPDATE bursts & repeated copies of the same image
        var existing = _entries.FirstOrDefault(e =>
            e.Kind == ClipboardEntryKind.Image &&
            ((!string.IsNullOrEmpty(e.ImageHash) && e.ImageHash == hash) ||
             (e.ImageWidth == w && e.ImageHeight == h && Math.Abs((now - e.Timestamp).TotalSeconds) <= 1.5)));

        if (existing is not null)
        {
            if (string.IsNullOrEmpty(existing.ImageHash)) existing.ImageHash = hash;
            bool isRecentBurst = Math.Abs((now - existing.Timestamp).TotalSeconds) <= 1.5;
            existing.Timestamp = now;
            if (!isRecentBurst)
            {
                _entries.Remove(existing);
                _entries.Insert(0, existing);
                TrimAndSave();
            }
            return;
        }

        Directory.CreateDirectory(AppPaths.ClipboardImagesDir);
        string id = Guid.NewGuid().ToString("N");
        string fileName = $"Winch_{now:yyyyMMdd_HHmmss}.png";
        string dest = Path.Combine(AppPaths.ClipboardImagesDir, $"{id[..8]}_{fileName}");

        if (originalPngBytes is { Length: > 0 })
        {
            File.WriteAllBytes(dest, originalPngBytes);
        }
        else
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(dest);
            encoder.Save(fs);
        }

        _entries.Insert(0, new ClipboardEntry
        {
            Id = id,
            Kind = ClipboardEntryKind.Image,
            ImagePath = dest,
            ImageHash = hash,
            ImageWidth = w,
            ImageHeight = h,
            Timestamp = now
        });
        TrimAndSave();
    }

    private static string ComputeImagePixelHash(BitmapSource bmp)
    {
        try
        {
            BitmapSource bgra = bmp.Format == PixelFormats.Bgra32
                ? bmp
                : new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth;
            int h = bgra.PixelHeight;
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            bgra.CopyPixels(pixels, stride, 0);
            return $"{w}x{h}:{Convert.ToHexString(SHA256.HashData(pixels))}";
        }
        catch
        {
            return $"{bmp.PixelWidth}x{bmp.PixelHeight}";
        }
    }

    private bool RecordFilePaths(IReadOnlyList<string> rawPaths, ClipboardSettings cfg)
    {
        var accepted = new List<string>(rawPaths.Count);
        long maxBytes = cfg.MaxFileSizeMb > 0 ? cfg.MaxFileSizeMb * 1024L * 1024L : long.MaxValue;
        long totalBytes = 0;

        foreach (string f in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(f)) continue;
            if (Directory.Exists(f))
            {
                accepted.Add(f);
            }
            else if (File.Exists(f))
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.Length <= maxBytes)
                    {
                        accepted.Add(f);
                        totalBytes += fi.Length;
                    }
                }
                catch { }
            }
        }

        if (accepted.Count == 0) return false;

        bool singleIsDir = accepted.Count == 1 && Directory.Exists(accepted[0]);
        int folderItemCount = singleIsDir ? CountFolderItemsSafe(accepted[0]) : -1;

        string sig = string.Join("|", accepted);
        var existing = _entries.FirstOrDefault(e =>
            e.Kind == ClipboardEntryKind.Files && string.Join("|", e.FilePaths) == sig);
        bool wasPinned = existing?.IsPinned ?? false;
        if (existing is not null) _entries.Remove(existing);

        _entries.Insert(0, new ClipboardEntry
        {
            Kind = ClipboardEntryKind.Files,
            FilePaths = accepted,
            TotalBytes = totalBytes,
            SingleIsDirectory = singleIsDir,
            FolderItemCount = folderItemCount,
            IsPinned = wasPinned,
            Timestamp = DateTime.Now
        });
        TrimAndSave();
        return true;
    }

    private static int CountFolderItemsSafe(string dirPath)
    {
        try
        {
            int count = 0;
            foreach (string _ in Directory.EnumerateFileSystemEntries(dirPath))
            {
                count++;
                if (count >= 999) break;
            }
            return count;
        }
        catch
        {
            return -1;
        }
    }

    private void SuppressInternalClipboardEvents() =>
        _suppressUntilTick = Environment.TickCount64 + 280;

    public bool TogglePin(string id)
    {
        var entry = _entries.FirstOrDefault(e => e.Id == id);
        if (entry is null) return false;
        entry.IsPinned = !entry.IsPinned;
        SortEntries();
        Save();
        HistoryChanged?.Invoke();
        return entry.IsPinned;
    }

    public void PinMany(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(ids);
        var targets = _entries.Where(e => set.Contains(e.Id)).ToList();
        if (targets.Count == 0) return;

        bool targetPin = targets.Any(e => !e.IsPinned);
        foreach (var e in targets) e.IsPinned = targetPin;
        SortEntries();
        Save();
        HistoryChanged?.Invoke();
    }

    public bool UpdateText(string id, string newText)
    {
        var entry = _entries.FirstOrDefault(e => e.Id == id && e.Kind == ClipboardEntryKind.Text);
        if (entry is null || string.IsNullOrWhiteSpace(newText)) return false;
        entry.Text = newText;
        entry.Timestamp = DateTime.Now;
        Save();
        HistoryChanged?.Invoke();
        return true;
    }

    public void Remove(string id)
    {
        var entry = _entries.FirstOrDefault(e => e.Id == id);
        if (entry is null) return;
        _entries.Remove(entry);
        DeleteImageIfOwned(entry);
        Save();
        HistoryChanged?.Invoke();
    }

    public void RemoveMany(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(ids);
        bool changed = false;
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            if (set.Contains(_entries[i].Id))
            {
                DeleteImageIfOwned(_entries[i]);
                _entries.RemoveAt(i);
                changed = true;
            }
        }
        if (changed)
        {
            Save();
            HistoryChanged?.Invoke();
        }
    }

    public void Clear(bool includePinned = false)
    {
        if (!includePinned && _entries.Any(e => !e.IsPinned))
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (!_entries[i].IsPinned)
                {
                    DeleteImageIfOwned(_entries[i]);
                    _entries.RemoveAt(i);
                }
            }
        }
        else
        {
            foreach (var e in _entries) DeleteImageIfOwned(e);
            _entries.Clear();
        }

        Save();
        HistoryChanged?.Invoke();
    }

    public bool CopyEntryOnly(ClipboardEntry entry)
    {
        SuppressInternalClipboardEvents();
        try
        {
            if (entry.Kind == ClipboardEntryKind.Text)
            {
                System.Windows.Clipboard.SetText(entry.Text);
                return true;
            }
            if (entry.Kind == ClipboardEntryKind.Image)
            {
                var bmp = ShellIconHelper.TryLoadFullImage(entry.ImagePath);
                if (bmp is null) return false;
                System.Windows.Clipboard.SetImage(bmp);
                return true;
            }
            if (entry.FilePaths.Count > 0)
            {
                var valid = entry.FilePaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
                if (valid.Count == 0) return false;
                SetFilesOnClipboard(valid);
                return true;
            }
        }
        catch { }
        return false;
    }

    public bool CopySingleFilePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path))) return false;
        SuppressInternalClipboardEvents();
        try
        {
            SetFilesOnClipboard([path]);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void SetFilesOnClipboard(IReadOnlyList<string> paths)
    {
        var col = new StringCollection();
        foreach (string p in paths) col.Add(p);

        var dataObj = new DataObject();
        dataObj.SetFileDropList(col);

        // Also include VS Code / Electron "code/file-list" so pasting works in BOTH Windows Explorer and VS Code!
        string uriLines = string.Join("\n", paths.Select(p => new Uri(Path.GetFullPath(p)).AbsoluteUri));
        dataObj.SetData("code/file-list", new MemoryStream(Encoding.UTF8.GetBytes(uriLines)));

        System.Windows.Clipboard.SetDataObject(dataObj, copy: true);
    }

    public bool CopyPlainText(string text)
    {
        SuppressInternalClipboardEvents();
        try
        {
            System.Windows.Clipboard.SetText(text, TextDataFormat.UnicodeText);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool CopyMultipleEntries(IEnumerable<ClipboardEntry> entries)
    {
        var list = entries.ToList();
        if (list.Count == 0) return false;
        if (list.Count == 1) return CopyEntryOnly(list[0]);

        // If all are files, copy all paths as a file drop list; otherwise join text/paths cleanly
        if (list.All(e => e.Kind == ClipboardEntryKind.Files))
        {
            var valid = list.SelectMany(e => e.FilePaths).Where(p => File.Exists(p) || Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (valid.Count == 0) return false;
            SuppressInternalClipboardEvents();
            try { SetFilesOnClipboard(valid); return true; }
            catch { return false; }
        }

        string joined = string.Join(Environment.NewLine, list.Select(e => e.Kind switch
        {
            ClipboardEntryKind.Text => e.Text,
            ClipboardEntryKind.Image => e.ImagePath,
            _ => string.Join(Environment.NewLine, e.FilePaths)
        }));
        return CopyPlainText(joined);
    }

    public async Task PasteTextAsync(string text, IntPtr targetHwnd)
    {
        SuppressInternalClipboardEvents();
        try { System.Windows.Clipboard.SetText(text); }
        catch { return; }

        await SendPasteToWindowAsync(targetHwnd);
    }

    public async Task PasteSingleFilePathAsync(string path, IntPtr targetHwnd)
    {
        if (!CopySingleFilePath(path)) return;
        await SendPasteToWindowAsync(targetHwnd);
    }

    public async Task PasteEntryAsync(ClipboardEntry entry, IntPtr targetHwnd)
    {
        if (!CopyEntryOnly(entry)) return;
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

    private void SortEntries()
    {
        var ordered = _entries
            .OrderByDescending(e => e.IsPinned)
            .ThenByDescending(e => e.Timestamp)
            .ToList();
        _entries.Clear();
        _entries.AddRange(ordered);
    }

    public void EnforceHistoryLimit() => TrimAndSave();

    private void TrimAndSave()
    {
        SortEntries();
        int limit = Math.Max(1, _settingsService.Current.Clipboard.HistoryLimit);
        while (_entries.Count > limit)
        {
            var victim = _entries.LastOrDefault(e => !e.IsPinned);
            if (victim is null) break;
            _entries.Remove(victim);
            DeleteImageIfOwned(victim);
        }
        Save();
        HistoryChanged?.Invoke();
    }

    private static void DeleteImageIfOwned(ClipboardEntry entry)
    {
        if (entry.Kind == ClipboardEntryKind.Image && !string.IsNullOrWhiteSpace(entry.ImagePath))
        {
            try { if (File.Exists(entry.ImagePath)) File.Delete(entry.ImagePath); } catch { }
        }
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
        _captureCts?.Cancel();
        _captureCts?.Dispose();
        _captureCts = null;
        if (_hwndSource is not null)
        {
            NativeMethods.RemoveClipboardFormatListener(_hwndSource.Handle);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
        if (!_settingsService.Current.Clipboard.KeepAfterShutdown)
        {
            foreach (var e in _entries) DeleteImageIfOwned(e);
            if (File.Exists(_historyPath))
            {
                try { File.Delete(_historyPath); } catch { }
            }
        }
    }
}
