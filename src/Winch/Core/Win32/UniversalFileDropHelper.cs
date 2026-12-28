using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Winch.Core.Win32;

public sealed record VirtualDroppedFile(string FileName, byte[] Data);

public sealed record ExtractedDropPayload(
    List<string> Paths,
    List<VirtualDroppedFile> VirtualFiles,
    BitmapSource? Image,
    byte[]? PngBytes,
    int SkippedVirtualTooLarge = 0)
{
    public bool HasAny =>
        Paths.Count > 0 ||
        VirtualFiles.Count > 0 ||
        Image is not null ||
        PngBytes is { Length: > 0 } ||
        SkippedVirtualTooLarge > 0;
}

/// <summary>
/// Universal Windows file, folder, virtual-file, and image extractor for Drag &amp; Drop and Clipboard.
/// Covers Explorer (CF_HDROP), Shell virtual views (Shell IDList Array), VS Code / Antigravity / Cursor
/// (code/file-list, Chromium Web Custom MIME Pickle, DownloadURL), cross-platform apps (text/uri-list,
/// FileNameW, UniformResourceLocatorW), Outlook / 7-Zip / WinRAR / MTP / ZIP Explorer (FileGroupDescriptorW
/// + COM FileContents), plain local file paths, and dragged/pasted PNG or Bitmap images.
/// </summary>
public static class UniversalFileDropHelper
{
    private const uint FileAttributeDirectory = 0x10;
    private const uint FdAttributes = 0x00000004;
    private const uint FdFileSize = 0x00000040;
    private const int FileDescriptorWSize = 592;
    private const int FileDescriptorASize = 332;
    private const int FileNameOffset = 72;

    private static readonly uint CfCodeFileList = NativeMethods.RegisterClipboardFormat("code/file-list");
    private static readonly uint CfTextUriList = NativeMethods.RegisterClipboardFormat("text/uri-list");
    private static readonly uint CfFileNameW = NativeMethods.RegisterClipboardFormat("FileNameW");
    private static readonly uint CfFileNameA = NativeMethods.RegisterClipboardFormat("FileName");
    private static readonly uint CfShellIdList = NativeMethods.RegisterClipboardFormat("Shell IDList Array");
    private static readonly uint CfChromiumCustom = NativeMethods.RegisterClipboardFormat("Chromium Web Custom MIME Data Format");
    private static readonly uint CfUniformUrlW = NativeMethods.RegisterClipboardFormat("UniformResourceLocatorW");
    private static readonly uint CfFileContents = NativeMethods.RegisterClipboardFormat("FileContents");

    private static readonly string[] InstantAcceptFormats =
    [
        DataFormats.FileDrop,
        "Shell IDList Array",
        "code/file-list",
        "text/uri-list",
        "FileNameW",
        "FileName",
        "FileGroupDescriptorW",
        "FileGroupDescriptor",
        "PNG",
        DataFormats.Bitmap,
        DataFormats.Dib
    ];

    public static bool CanAcceptDrag(System.Windows.IDataObject? data)
    {
        if (data is null) return false;

        try
        {
            foreach (string fmt in InstantAcceptFormats)
            {
                if (data.GetDataPresent(fmt)) return true;
            }

            if (data.GetDataPresent("Chromium Web Custom MIME Data Format"))
            {
                byte[]? pickle = ReadBytesFromDataObject(data, "Chromium Web Custom MIME Data Format");
                if (pickle is { Length: >= 8 })
                {
                    var probe = new List<string>();
                    ParseChromiumCustomMimeData(pickle, probe);
                    if (probe.Count > 0) return true;
                }
            }

            if (data.GetDataPresent("DownloadURL"))
            {
                string? dlUrl = ReadUtf8StringFromDataObject(data, "DownloadURL");
                if (!string.IsNullOrWhiteSpace(dlUrl) && dlUrl.Contains("file://", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            foreach (string fmt in data.GetFormats())
            {
                if (string.IsNullOrEmpty(fmt)) continue;
                if (fmt.Contains("file-list", StringComparison.OrdinalIgnoreCase) ||
                    fmt.Contains("uri-list", StringComparison.OrdinalIgnoreCase) ||
                    fmt.Contains("resourceurls", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (data.GetDataPresent("UniformResourceLocatorW") || data.GetDataPresent("UniformResourceLocator"))
            {
                string? url = ReadTextFormatFromDataObject(data, "UniformResourceLocatorW", unicode: true)
                    ?? ReadTextFormatFromDataObject(data, "UniformResourceLocator", unicode: false);
                if (!string.IsNullOrWhiteSpace(url) && url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text))
            {
                string? txt = (data.GetData(DataFormats.UnicodeText) as string)
                    ?? (data.GetData(DataFormats.Text) as string);
                if (!string.IsNullOrWhiteSpace(txt) && TryParseStrictExistingPathList(txt, out _))
                {
                    return true;
                }
            }
        }
        catch { }

        return false;
    }

    public static ExtractedDropPayload ExtractFromDragData(System.Windows.IDataObject? data, long maxVirtualFileBytes)
    {
        var paths = new List<string>();
        var virtualFiles = new List<VirtualDroppedFile>();
        int skippedVirtualTooLarge = 0;

        if (data is null)
        {
            return new ExtractedDropPayload(paths, virtualFiles, null, null);
        }

        // 1) Standard Windows CF_HDROP / FileDrop
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] dropped)
            {
                foreach (string f in dropped)
                {
                    AddIfExistingPath(f, paths);
                }
            }
        }
        catch { }

        // 2) Windows Shell virtual views (Explorer Search, Quick Access, OneDrive, Libraries)
        if (paths.Count == 0)
        {
            try
            {
                byte[]? cida = ReadBytesFromDataObject(data, "Shell IDList Array");
                if (cida is { Length: >= 12 })
                {
                    ParseShellIdListBytes(cida, paths);
                }
            }
            catch { }
        }

        // 3) VS Code / Antigravity / Cursor / Windsurf ("code/file-list")
        if (paths.Count == 0)
        {
            try
            {
                string? codeList = ReadUtf8StringFromDataObject(data, "code/file-list");
                if (!string.IsNullOrWhiteSpace(codeList))
                {
                    ParseUriOrPathList(codeList, paths);
                }
            }
            catch { }
        }

        // 4) Cross-platform URI list ("text/uri-list")
        if (paths.Count == 0)
        {
            try
            {
                string? uriList = ReadUtf8StringFromDataObject(data, "text/uri-list");
                if (!string.IsNullOrWhiteSpace(uriList))
                {
                    ParseUriOrPathList(uriList, paths);
                }
            }
            catch { }
        }

        // 5) Chromium / Electron Web Custom MIME Data Format (Pickle)
        if (paths.Count == 0)
        {
            try
            {
                byte[]? pickle = ReadBytesFromDataObject(data, "Chromium Web Custom MIME Data Format");
                if (pickle is { Length: >= 8 })
                {
                    ParseChromiumCustomMimeData(pickle, paths);
                }
            }
            catch { }
        }

        // 6) Single-file OLE FileNameW / FileName
        if (paths.Count == 0)
        {
            TryReadFileNameFormat(data, "FileNameW", unicode: true, paths);
        }
        if (paths.Count == 0)
        {
            TryReadFileNameFormat(data, "FileName", unicode: false, paths);
        }

        // 7) UniformResourceLocatorW / UniformResourceLocator / DownloadURL (file://)
        if (paths.Count == 0)
        {
            try
            {
                string? url = ReadTextFormatFromDataObject(data, "UniformResourceLocatorW", unicode: true)
                    ?? ReadTextFormatFromDataObject(data, "UniformResourceLocator", unicode: false);
                if (!string.IsNullOrWhiteSpace(url) && url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    ParseUriOrPathList(url, paths);
                }
            }
            catch { }
        }
        if (paths.Count == 0)
        {
            try
            {
                string? dlUrl = ReadUtf8StringFromDataObject(data, "DownloadURL");
                if (!string.IsNullOrWhiteSpace(dlUrl))
                {
                    int idx = dlUrl.IndexOf("file://", StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0) ParseUriOrPathList(dlUrl[idx..], paths);
                }
            }
            catch { }
        }

        // 8) Generic scan for custom IDE/Electron formats (*file-list*, *uri-list*, *resourceurls*)
        if (paths.Count == 0)
        {
            try
            {
                foreach (string fmt in data.GetFormats())
                {
                    if (string.IsNullOrEmpty(fmt)) continue;
                    if (fmt.Contains("file-list", StringComparison.OrdinalIgnoreCase) ||
                        fmt.Contains("uri-list", StringComparison.OrdinalIgnoreCase) ||
                        fmt.Contains("resourceurls", StringComparison.OrdinalIgnoreCase))
                    {
                        string? content = ReadUtf8StringFromDataObject(data, fmt);
                        if (!string.IsNullOrWhiteSpace(content))
                        {
                            ParseUriOrPathList(content, paths);
                            if (paths.Count > 0) break;
                        }
                    }
                }
            }
            catch { }
        }

        // 9) Plain text strictly resolving to existing local file/folder paths (Terminal / Copy Path)
        if (paths.Count == 0)
        {
            try
            {
                string? txt = (data.GetDataPresent(DataFormats.UnicodeText) ? data.GetData(DataFormats.UnicodeText) as string : null)
                    ?? (data.GetDataPresent(DataFormats.Text) ? data.GetData(DataFormats.Text) as string : null);
                if (!string.IsNullOrWhiteSpace(txt) && TryParseStrictExistingPathList(txt, out var parsed))
                {
                    paths.AddRange(parsed);
                }
            }
            catch { }
        }

        if (paths.Count > 0)
        {
            return new ExtractedDropPayload(DeduplicatePaths(paths), virtualFiles, null, null);
        }

        // 10) Virtual files: Outlook attachments, 7-Zip, WinRAR, ZIP Explorer, MTP devices, Chrome image files
        skippedVirtualTooLarge = TryExtractVirtualFiles(data, maxVirtualFileBytes, virtualFiles);
        if (virtualFiles.Count > 0 || skippedVirtualTooLarge > 0)
        {
            return new ExtractedDropPayload(paths, virtualFiles, null, null, skippedVirtualTooLarge);
        }

        // 11) Dragged PNG or Bitmap image
        var (img, pngBytes) = TryExtractImageFromDataObject(data);
        return new ExtractedDropPayload(paths, virtualFiles, img, pngBytes);
    }

    public static ExtractedDropPayload ExtractFromClipboard(IntPtr ownerHwnd, long maxVirtualFileBytes)
    {
        var paths = new List<string>();
        TryReadFilePathsWin32Clipboard(ownerHwnd, paths);
        if (paths.Count > 0)
        {
            return new ExtractedDropPayload(DeduplicatePaths(paths), [], null, null);
        }

        try
        {
            var data = System.Windows.Clipboard.GetDataObject();
            if (data is not null)
            {
                var extracted = ExtractFromDragData(data, maxVirtualFileBytes);
                if (extracted.HasAny) return extracted;
            }
        }
        catch { }

        try
        {
            if (System.Windows.Clipboard.ContainsImage())
            {
                var bmp = System.Windows.Clipboard.GetImage();
                if (bmp is not null && bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
                {
                    return new ExtractedDropPayload([], [], bmp, null);
                }
            }
        }
        catch { }

        return new ExtractedDropPayload([], [], null, null);
    }

    /// <summary>
    /// Creates a multi-format DataObject so dragging or copying out of Dropper works in Explorer,
    /// Desktop, VS Code / Antigravity / Cursor, Electron apps, and browsers.
    /// </summary>
    public static DataObject CreateUniversalFileDataObject(IReadOnlyList<string> paths)
    {
        string[] arr = paths.ToArray();
        var data = new DataObject();
        var col = new StringCollection();
        col.AddRange(arr);
        data.SetFileDropList(col);

        var uris = new List<string>(arr.Length);
        foreach (string p in arr)
        {
            try { uris.Add(new Uri(Path.GetFullPath(p)).AbsoluteUri); }
            catch { }
        }

        if (uris.Count > 0)
        {
            byte[] codeBytes = Encoding.UTF8.GetBytes(string.Join("\n", uris));
            data.SetData("code/file-list", new MemoryStream(codeBytes), autoConvert: false);

            byte[] uriListBytes = Encoding.UTF8.GetBytes(string.Join("\r\n", uris) + "\r\n");
            data.SetData("text/uri-list", new MemoryStream(uriListBytes), autoConvert: false);
        }

        return data;
    }

    // -------------------------------------------------------------------------
    // Virtual File Extraction (FileGroupDescriptorW / FileGroupDescriptor + FileContents)
    // -------------------------------------------------------------------------

    private static int TryExtractVirtualFiles(
        System.Windows.IDataObject data,
        long maxVirtualFileBytes,
        List<VirtualDroppedFile> target)
    {
        int skippedTooLarge = 0;
        if (data is not System.Runtime.InteropServices.ComTypes.IDataObject comData) return 0;

        bool isUnicode;
        byte[]? descBytes;
        try
        {
            if (data.GetDataPresent("FileGroupDescriptorW"))
            {
                isUnicode = true;
                descBytes = ReadBytesFromDataObject(data, "FileGroupDescriptorW");
            }
            else if (data.GetDataPresent("FileGroupDescriptor"))
            {
                isUnicode = false;
                descBytes = ReadBytesFromDataObject(data, "FileGroupDescriptor");
            }
            else
            {
                return 0;
            }
        }
        catch
        {
            return 0;
        }

        if (descBytes is null || descBytes.Length < 4 || CfFileContents == 0) return 0;

        uint count = BitConverter.ToUInt32(descBytes, 0);
        if (count == 0 || count > 64) return 0;

        int itemSize = isUnicode ? FileDescriptorWSize : FileDescriptorASize;
        for (int i = 0; i < count; i++)
        {
            int offset = 4 + (i * itemSize);
            if (offset + itemSize > descBytes.Length) break;

            uint dwFlags = BitConverter.ToUInt32(descBytes, offset);
            uint dwAttrs = BitConverter.ToUInt32(descBytes, offset + 36);
            if ((dwFlags & FdAttributes) != 0 && (dwAttrs & FileAttributeDirectory) != 0)
            {
                continue; // Skip virtual directory header entries
            }

            if ((dwFlags & FdFileSize) != 0)
            {
                uint sizeHi = BitConverter.ToUInt32(descBytes, offset + 64);
                uint sizeLo = BitConverter.ToUInt32(descBytes, offset + 68);
                long declaredSize = ((long)sizeHi << 32) | sizeLo;
                if (declaredSize > maxVirtualFileBytes)
                {
                    skippedTooLarge++;
                    continue;
                }
            }

            string rawName = isUnicode
                ? ReadNullTerminatedUnicode(descBytes, offset + FileNameOffset, 520)
                : ReadNullTerminatedAnsi(descBytes, offset + FileNameOffset, 260);
            string fileName = Path.GetFileName(rawName.Trim().Replace('/', '\\'));
            if (string.IsNullOrWhiteSpace(fileName)) fileName = $"DroppedFile_{i + 1}";

            var (bytes, tooLarge) = ReadComFileContents(comData, i, count == 1, maxVirtualFileBytes);
            if (tooLarge)
            {
                skippedTooLarge++;
                continue;
            }
            if (bytes is { Length: > 0 })
            {
                target.Add(new VirtualDroppedFile(fileName, bytes));
            }
        }

        return skippedTooLarge;
    }

    private static (byte[]? Bytes, bool TooLarge) ReadComFileContents(
        System.Runtime.InteropServices.ComTypes.IDataObject comData,
        int index,
        bool allowFallbackMinusOne,
        long maxBytes)
    {
        var result = TryReadComFileContentsAtIndex(comData, index, maxBytes);
        if (result.Bytes is not null || result.TooLarge || !allowFallbackMinusOne)
        {
            return result;
        }
        return TryReadComFileContentsAtIndex(comData, -1, maxBytes);
    }

    private static (byte[]? Bytes, bool TooLarge) TryReadComFileContentsAtIndex(
        System.Runtime.InteropServices.ComTypes.IDataObject comData,
        int lindex,
        long maxBytes)
    {
        var fmt = new FORMATETC
        {
            cfFormat = unchecked((short)CfFileContents),
            ptd = IntPtr.Zero,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = lindex,
            tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL
        };

        STGMEDIUM medium;
        try
        {
            comData.GetData(ref fmt, out medium);
        }
        catch
        {
            return (null, false);
        }

        try
        {
            if (medium.tymed == TYMED.TYMED_ISTREAM && medium.unionmember != IntPtr.Zero)
            {
                object? obj = null;
                try
                {
                    obj = Marshal.GetObjectForIUnknown(medium.unionmember);
                    if (obj is IStream stream)
                    {
                        return ReadIStreamBounded(stream, maxBytes);
                    }
                }
                finally
                {
                    if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
                }
            }
            else if (medium.tymed == TYMED.TYMED_HGLOBAL && medium.unionmember != IntPtr.Zero)
            {
                ulong sz = NativeMethods.GlobalSize(medium.unionmember).ToUInt64();
                if (sz == 0) return (null, false);
                if (sz > (ulong)Math.Max(0, maxBytes) || sz > int.MaxValue) return (null, true);

                IntPtr ptr = NativeMethods.GlobalLock(medium.unionmember);
                if (ptr == IntPtr.Zero) return (null, false);
                try
                {
                    var buf = new byte[(int)sz];
                    Marshal.Copy(ptr, buf, 0, buf.Length);
                    return (buf, false);
                }
                finally
                {
                    NativeMethods.GlobalUnlock(medium.unionmember);
                }
            }
        }
        catch { }
        finally
        {
            try { NativeMethods.ReleaseStgMedium(ref medium); } catch { }
        }

        return (null, false);
    }

    private static (byte[]? Bytes, bool TooLarge) ReadIStreamBounded(IStream stream, long maxBytes)
    {
        try
        {
            // Reset stream to start in case provider left seek pointer at end
            stream.Seek(0, 0, IntPtr.Zero);
        }
        catch { }

        using var ms = new MemoryStream();
        byte[] chunk = new byte[65536];
        IntPtr readPtr = Marshal.AllocCoTaskMem(sizeof(int));
        try
        {
            while (true)
            {
                Marshal.WriteInt32(readPtr, 0);
                stream.Read(chunk, chunk.Length, readPtr);
                int read = Marshal.ReadInt32(readPtr);
                if (read <= 0) break;

                if (ms.Length + read > maxBytes)
                {
                    return (null, true);
                }
                ms.Write(chunk, 0, read);
            }
            return (ms.ToArray(), false);
        }
        finally
        {
            Marshal.FreeCoTaskMem(readPtr);
        }
    }

    // -------------------------------------------------------------------------
    // Direct Win32 Clipboard File Extraction (for Ctrl+V in Dropper)
    // -------------------------------------------------------------------------

    private static void TryReadFilePathsWin32Clipboard(IntPtr ownerHwnd, List<string> paths)
    {
        if (!NativeMethods.OpenClipboard(ownerHwnd)) return;
        try
        {
            if (NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_HDROP))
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
                            AddIfExistingPath(sb.ToString(), paths);
                        }
                    }
                }
                if (paths.Count > 0) return;
            }

            if (CfShellIdList != 0 && NativeMethods.IsClipboardFormatAvailable(CfShellIdList))
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfShellIdList);
                if (raw is { Length: >= 12 }) ParseShellIdListBytes(raw, paths);
                if (paths.Count > 0) return;
            }

            if (CfCodeFileList != 0 && NativeMethods.IsClipboardFormatAvailable(CfCodeFileList))
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfCodeFileList);
                if (raw is { Length: > 0 }) ParseUriOrPathList(Encoding.UTF8.GetString(raw).TrimEnd('\0'), paths);
                if (paths.Count > 0) return;
            }

            if (CfTextUriList != 0 && NativeMethods.IsClipboardFormatAvailable(CfTextUriList))
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfTextUriList);
                if (raw is { Length: > 0 }) ParseUriOrPathList(Encoding.UTF8.GetString(raw).TrimEnd('\0'), paths);
                if (paths.Count > 0) return;
            }

            if (CfChromiumCustom != 0 && NativeMethods.IsClipboardFormatAvailable(CfChromiumCustom))
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfChromiumCustom);
                if (raw is { Length: >= 8 }) ParseChromiumCustomMimeData(raw, paths);
                if (paths.Count > 0) return;
            }

            if (CfFileNameW != 0 && NativeMethods.IsClipboardFormatAvailable(CfFileNameW))
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfFileNameW);
                if (raw is { Length: >= 2 }) AddIfExistingPath(ReadNullTerminatedUnicode(raw, 0, raw.Length), paths);
                if (paths.Count > 0) return;
            }

            if (CfFileNameA != 0 && NativeMethods.IsClipboardFormatAvailable(CfFileNameA))
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfFileNameA);
                if (raw is { Length: >= 1 }) AddIfExistingPath(ReadNullTerminatedAnsi(raw, 0, raw.Length), paths);
                if (paths.Count > 0) return;
            }

            if (CfUniformUrlW != 0 && NativeMethods.IsClipboardFormatAvailable(CfUniformUrlW))
            {
                byte[]? raw = ReadClipboardHGlobalBytes(CfUniformUrlW);
                if (raw is { Length: >= 2 })
                {
                    string url = ReadNullTerminatedUnicode(raw, 0, raw.Length).Trim();
                    if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                    {
                        ParseUriOrPathList(url, paths);
                    }
                }
                if (paths.Count > 0) return;
            }

            uint fmt = 0;
            var nameBuf = new StringBuilder(128);
            while ((fmt = NativeMethods.EnumClipboardFormats(fmt)) != 0)
            {
                if (fmt < 0xC000) continue;
                nameBuf.Clear();
                if (NativeMethods.GetClipboardFormatName(fmt, nameBuf, nameBuf.Capacity) <= 0) continue;
                string fmtName = nameBuf.ToString();
                if (fmtName.Contains("file-list", StringComparison.OrdinalIgnoreCase) ||
                    fmtName.Contains("uri-list", StringComparison.OrdinalIgnoreCase) ||
                    fmtName.Contains("resourceurls", StringComparison.OrdinalIgnoreCase))
                {
                    byte[]? raw = ReadClipboardHGlobalBytes(fmt);
                    if (raw is { Length: > 0 })
                    {
                        ParseUriOrPathList(Encoding.UTF8.GetString(raw).TrimEnd('\0'), paths);
                        if (paths.Count > 0) return;
                    }
                }
            }
        }
        catch { }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    // -------------------------------------------------------------------------
    // Shared Format Decoders
    // -------------------------------------------------------------------------

    private static (BitmapSource? Image, byte[]? PngBytes) TryExtractImageFromDataObject(System.Windows.IDataObject data)
    {
        try
        {
            if (data.GetDataPresent("PNG"))
            {
                byte[]? pngBytes = ReadBytesFromDataObject(data, "PNG");
                if (pngBytes is { Length: > 16 })
                {
                    using var checkMs = new MemoryStream(pngBytes);
                    var decoder = BitmapDecoder.Create(checkMs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    if (decoder.Frames.Count > 0 && decoder.Frames[0].PixelWidth > 0 && decoder.Frames[0].PixelHeight > 0)
                    {
                        return (decoder.Frames[0], pngBytes);
                    }
                }
            }
        }
        catch { }

        try
        {
            if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bmp &&
                bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
            {
                return (bmp, null);
            }
        }
        catch { }

        return (null, null);
    }

    private static void ParseShellIdListBytes(byte[] raw, List<string> target)
    {
        if (raw.Length < 12) return;
        GCHandle handle = GCHandle.Alloc(raw, GCHandleType.Pinned);
        try
        {
            IntPtr ptr = handle.AddrOfPinnedObject();
            int size = raw.Length;
            int count = Marshal.ReadInt32(ptr, 0);
            if (count <= 0 || count > 2048 || (8 + count * 4) > size) return;

            int parentOffset = Marshal.ReadInt32(ptr, 4);
            if (parentOffset <= 0 || parentOffset >= size) return;
            IntPtr parentPidl = IntPtr.Add(ptr, parentOffset);

            var sb = new StringBuilder(1024);
            for (int i = 1; i <= count; i++)
            {
                int itemOffset = Marshal.ReadInt32(ptr, 4 + (i * 4));
                if (itemOffset <= 0 || itemOffset >= size) continue;

                IntPtr childPidl = IntPtr.Add(ptr, itemOffset);
                IntPtr fullPidl = NativeMethods.ILCombine(parentPidl, childPidl);
                if (fullPidl == IntPtr.Zero) continue;
                try
                {
                    sb.Clear();
                    if (NativeMethods.SHGetPathFromIDListW(fullPidl, sb))
                    {
                        AddIfExistingPath(sb.ToString(), target);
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
            handle.Free();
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
                    mime.Contains("resourceurls", StringComparison.OrdinalIgnoreCase) ||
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

    private static void TryReadFileNameFormat(System.Windows.IDataObject data, string format, bool unicode, List<string> target)
    {
        try
        {
            if (!data.GetDataPresent(format)) return;
            object? obj = data.GetData(format);
            if (obj is string[] arr)
            {
                foreach (string s in arr) AddIfExistingPath(s, target);
            }
            else if (obj is string str)
            {
                AddIfExistingPath(str, target);
            }
            else if (obj is MemoryStream ms)
            {
                byte[] raw = ms.ToArray();
                string p = unicode
                    ? ReadNullTerminatedUnicode(raw, 0, raw.Length)
                    : ReadNullTerminatedAnsi(raw, 0, raw.Length);
                AddIfExistingPath(p, target);
            }
        }
        catch { }
    }

    private static byte[]? ReadBytesFromDataObject(System.Windows.IDataObject data, string format)
    {
        if (!data.GetDataPresent(format)) return null;
        object? obj = data.GetData(format);
        if (obj is MemoryStream ms) return ms.ToArray();
        if (obj is byte[] bytes) return bytes;
        if (obj is Stream stream)
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
        return null;
    }

    private static string? ReadUtf8StringFromDataObject(System.Windows.IDataObject data, string format)
    {
        if (!data.GetDataPresent(format)) return null;
        object? obj = data.GetData(format);
        if (obj is string s) return s.TrimEnd('\0');
        if (obj is string[] arr) return string.Join("\n", arr);
        if (obj is MemoryStream ms) return Encoding.UTF8.GetString(ms.ToArray()).TrimEnd('\0');
        if (obj is byte[] b) return Encoding.UTF8.GetString(b).TrimEnd('\0');
        return null;
    }

    private static string? ReadTextFormatFromDataObject(System.Windows.IDataObject data, string format, bool unicode)
    {
        if (!data.GetDataPresent(format)) return null;
        object? obj = data.GetData(format);
        if (obj is string s) return s.TrimEnd('\0');
        if (obj is MemoryStream ms)
        {
            byte[] raw = ms.ToArray();
            return unicode
                ? ReadNullTerminatedUnicode(raw, 0, raw.Length)
                : ReadNullTerminatedAnsi(raw, 0, raw.Length);
        }
        return null;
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

        string cleaned = text.Trim();
        IEnumerable<string> rawTokens;
        if (cleaned.StartsWith('[') && cleaned.EndsWith(']'))
        {
            string[]? parsedJson = null;
            try { parsedJson = JsonSerializer.Deserialize<string[]>(cleaned); } catch { }
            rawTokens = parsedJson ?? cleaned[1..^1].Split(',', StringSplitOptions.RemoveEmptyEntries);
        }
        else
        {
            rawTokens = cleaned.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        }

        foreach (string rawLine in rawTokens)
        {
            string line = rawLine.Trim().Trim('"', '\'', '\0');
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;

            string? resolved = TryConvertFileUriOrPath(line);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                AddIfExistingPath(resolved, target);
            }
        }
    }

    /// <summary>
    /// Accepts plain text ONLY when every non-empty line is a real existing local file or folder path (or file:// URI).
    /// Prevents ordinary copied or dragged text paragraphs from being misidentified as files.
    /// </summary>
    private static bool TryParseStrictExistingPathList(string text, out List<string> paths)
    {
        paths = [];
        if (string.IsNullOrWhiteSpace(text) || text.Length > 32768) return false;

        string[] lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || lines.Length > 64) return false;

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim().Trim('"', '\'');
            if (string.IsNullOrWhiteSpace(line)) continue;

            string? resolved = TryConvertFileUriOrPath(line);
            if (string.IsNullOrWhiteSpace(resolved) || (!File.Exists(resolved) && !Directory.Exists(resolved)))
            {
                paths.Clear();
                return false;
            }
            paths.Add(resolved);
        }

        return paths.Count > 0;
    }

    private static string? TryConvertFileUriOrPath(string raw)
    {
        if (raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            string body = raw[7..];
            bool isLocal = body.StartsWith('/');
            string decoded = Uri.UnescapeDataString(body);
            if (isLocal)
            {
                if (decoded.Length >= 3 && decoded[0] == '/' && char.IsLetter(decoded[1]) && decoded[2] == ':')
                {
                    decoded = decoded[1..];
                }
                string winPath = decoded.Replace('/', '\\');
                try { return Path.GetFullPath(winPath); } catch { return winPath; }
            }
            return @"\\" + decoded.Replace('/', '\\');
        }

        if (raw.Length >= 3 && char.IsLetter(raw[0]) && raw[1] == ':' && (raw[2] == '\\' || raw[2] == '/'))
        {
            try { return Path.GetFullPath(raw); } catch { return raw; }
        }

        if (raw.StartsWith(@"\\", StringComparison.Ordinal) && raw.Length > 4)
        {
            try { return Path.GetFullPath(raw); } catch { return raw; }
        }

        return null;
    }

    private static void AddIfExistingPath(string? candidate, List<string> target)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return;
        string p = candidate.Trim().Trim('\0');
        if (File.Exists(p) || Directory.Exists(p))
        {
            target.Add(p);
        }
    }

    private static List<string> DeduplicatePaths(List<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = new List<string>(paths.Count);
        foreach (string p in paths)
        {
            if (seen.Add(p)) unique.Add(p);
        }
        return unique;
    }

    private static string ReadNullTerminatedUnicode(byte[] raw, int offset, int maxByteLen)
    {
        int len = Math.Min(maxByteLen, raw.Length - offset);
        if (len < 2) return string.Empty;
        string s = Encoding.Unicode.GetString(raw, offset, len);
        int nul = s.IndexOf('\0');
        return nul >= 0 ? s[..nul] : s;
    }

    private static string ReadNullTerminatedAnsi(byte[] raw, int offset, int maxByteLen)
    {
        int len = Math.Min(maxByteLen, raw.Length - offset);
        if (len < 1) return string.Empty;
        string s = Encoding.Default.GetString(raw, offset, len);
        int nul = s.IndexOf('\0');
        return nul >= 0 ? s[..nul] : s;
    }
}
