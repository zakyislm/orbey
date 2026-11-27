using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;
using WindowsAssistiveTouch.Features.Screenshot;

namespace WindowsAssistiveTouch.Features.ScreenRecord;

/// <summary>
/// Self-contained zero-dependency MJPEG AVI screen recorder (playable in Windows Media Player, VLC, browsers).
/// </summary>
public sealed class ScreenRecorderService : IDisposable
{
    private CancellationTokenSource? _cts;
    private Task? _recordTask;
    private DateTime _startedUtc;

    public bool IsRecording { get; private set; }
    public TimeSpan Elapsed => IsRecording ? DateTime.UtcNow - _startedUtc : TimeSpan.Zero;
    public string? LastOutputPath { get; private set; }

    public void Start(AppSettings settings)
    {
        if (IsRecording) return;

        string folder = string.IsNullOrWhiteSpace(settings.ScreenRecord.SaveLocation)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Recordings")
            : settings.ScreenRecord.SaveLocation;
        Directory.CreateDirectory(folder);

        string outputPath = Path.Combine(folder, $"Recording_{DateTime.Now:yyyyMMdd_HHmmss}.avi");
        LastOutputPath = outputPath;

        int fps = 15;
        int jpegQuality = settings.ScreenRecord.CompressionQuality switch
        {
            "High" => 85,
            "Low" => 55,
            _ => 72
        };

        int width = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
        int height = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
        int originX = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int originY = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);

        IsRecording = true;
        _startedUtc = DateTime.UtcNow;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _recordTask = Task.Run(() => RecordLoop(outputPath, originX, originY, width, height, fps, jpegQuality, ct), ct);
    }

    public async Task<string?> StopAsync()
    {
        if (!IsRecording) return LastOutputPath;
        IsRecording = false;
        _cts?.Cancel();
        if (_recordTask is not null)
        {
            try { await _recordTask; } catch { }
        }
        _cts?.Dispose();
        _cts = null;
        return LastOutputPath;
    }

    private static void RecordLoop(string path, int ox, int oy, int w, int h, int fps, int quality, CancellationToken ct)
    {
        var frameOffsets = new List<(uint Offset, uint Length)>();
        int frameDelayMs = 1000 / fps;

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        using var bw = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: true);

        // Write placeholder AVI headers (fixed up cleanly on stop)
        WriteHeaders(bw, w, h, fps, 0, 0, 0);
        long moviStart = fs.Position; // starts right after "movi" tag

        while (!ct.IsCancellationRequested)
        {
            long tickStart = Environment.TickCount64;
            try
            {
                var bmp = ScreenshotCaptureService.CaptureRectPixels(ox, oy, w, h);
                var encoder = new JpegBitmapEncoder { QualityLevel = quality };
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                byte[] jpeg = ms.ToArray();

                uint relOffset = (uint)(fs.Position - moviStart + 4);
                bw.Write(Encoding.ASCII.GetBytes("00dc"));
                bw.Write((uint)jpeg.Length);
                bw.Write(jpeg);
                if ((jpeg.Length & 1) == 1) bw.Write((byte)0);

                frameOffsets.Add((relOffset, (uint)jpeg.Length));
            }
            catch
            {
                // Skip transient capture errors
            }

            int spent = (int)(Environment.TickCount64 - tickStart);
            int wait = frameDelayMs - spent;
            if (wait > 1)
            {
                try { Task.Delay(wait, ct).Wait(ct); } catch { break; }
            }
        }

        long moviEnd = fs.Position;
        uint moviSize = (uint)(moviEnd - moviStart + 4);

        // Write idx1 index chunk so players can seek cleanly
        bw.Write(Encoding.ASCII.GetBytes("idx1"));
        bw.Write((uint)(frameOffsets.Count * 16));
        foreach (var (off, len) in frameOffsets)
        {
            bw.Write(Encoding.ASCII.GetBytes("00dc"));
            bw.Write(0x10u); // AVIIF_KEYFRAME
            bw.Write(off);
            bw.Write(len);
        }

        uint riffSize = (uint)(fs.Position - 8);
        uint maxFrameSize = frameOffsets.Count > 0 ? frameOffsets.Max(f => f.Length) : 0;

        fs.Position = 0;
        WriteHeaders(bw, w, h, fps, (uint)frameOffsets.Count, riffSize, moviSize, maxFrameSize);
        bw.Flush();
    }

    private static void WriteHeaders(BinaryWriter bw, int w, int h, int fps, uint frameCount, uint riffSize, uint moviSize, uint maxFrameSize = 0)
    {
        uint microSecPerFrame = (uint)(1_000_000 / Math.Max(1, fps));

        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(riffSize);
        bw.Write(Encoding.ASCII.GetBytes("AVI "));

        // hdrl LIST (size = 192)
        bw.Write(Encoding.ASCII.GetBytes("LIST"));
        bw.Write(192u);
        bw.Write(Encoding.ASCII.GetBytes("hdrl"));

        // avih (56 bytes)
        bw.Write(Encoding.ASCII.GetBytes("avih"));
        bw.Write(56u);
        bw.Write(microSecPerFrame);
        bw.Write(maxFrameSize * (uint)fps);
        bw.Write(0u);
        bw.Write(0x10u); // AVIF_HASINDEX
        bw.Write(frameCount);
        bw.Write(0u);
        bw.Write(1u); // 1 video stream
        bw.Write(maxFrameSize);
        bw.Write((uint)w);
        bw.Write((uint)h);
        bw.Write(0u); bw.Write(0u); bw.Write(0u); bw.Write(0u);

        // strl LIST (size = 116)
        bw.Write(Encoding.ASCII.GetBytes("LIST"));
        bw.Write(116u);
        bw.Write(Encoding.ASCII.GetBytes("strl"));

        // strh (56 bytes)
        bw.Write(Encoding.ASCII.GetBytes("strh"));
        bw.Write(56u);
        bw.Write(Encoding.ASCII.GetBytes("vids"));
        bw.Write(Encoding.ASCII.GetBytes("MJPG"));
        bw.Write(0u);
        bw.Write((ushort)0); bw.Write((ushort)0);
        bw.Write(0u);
        bw.Write(1u);
        bw.Write((uint)fps);
        bw.Write(0u);
        bw.Write(frameCount);
        bw.Write(maxFrameSize);
        bw.Write(0u);
        bw.Write(0u);
        bw.Write((short)0); bw.Write((short)0); bw.Write((short)w); bw.Write((short)h);

        // strf BITMAPINFOHEADER (40 bytes)
        bw.Write(Encoding.ASCII.GetBytes("strf"));
        bw.Write(40u);
        bw.Write(40u);
        bw.Write(w);
        bw.Write(h);
        bw.Write((ushort)1);
        bw.Write((ushort)24);
        bw.Write(Encoding.ASCII.GetBytes("MJPG"));
        bw.Write((uint)(w * h * 3));
        bw.Write(0); bw.Write(0); bw.Write(0u); bw.Write(0u);

        // movi LIST
        bw.Write(Encoding.ASCII.GetBytes("LIST"));
        bw.Write(moviSize);
        bw.Write(Encoding.ASCII.GetBytes("movi"));
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
