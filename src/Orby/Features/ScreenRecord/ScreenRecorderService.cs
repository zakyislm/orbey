using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Orby.Core.Settings;
using Orby.Core.Win32;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;

namespace Orby.Features.ScreenRecord;

/// <summary>
/// Hardware-accelerated H.264 + AAC MP4 screen recorder powered by Windows Media Foundation (WinRT)
/// and NAudio WASAPI (simultaneous System Audio loopback + Active Microphone stereo mixing),
/// with zero external binary dependencies.
/// Quality tiers control FPS, resolution, and bitrate:
/// - Low: 18 fps (up to 720p, 2.5 Mbps)
/// - Medium: 30 fps (up to 1080p, 6 Mbps)
/// - High: 60 fps (native up to 4K, 12 Mbps)
/// </summary>
public sealed class ScreenRecorderService : IDisposable
{
    private static readonly Guid MfMtDefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");

    private const int AudioSampleRate = 48000;
    private const int AudioChannels = 2;
    private const int AudioBitsPerSample = 16;
    private const int AudioPacketMs = 20;
    private const int AudioPacketFrames = AudioSampleRate * AudioPacketMs / 1000; // 960 stereo frames
    private const int AudioPacketFloats = AudioPacketFrames * AudioChannels; // 1920 floats
    private const int AudioPacketBytes = AudioPacketFloats * 2; // 3840 bytes (16-bit PCM)
    private const int MaxFifoFloats = AudioSampleRate * AudioChannels / 3; // Cap ~333ms jitter cushion without drift

    private static readonly string[] ExcludedLoopbackKeywords =
    [
        "stereo mix",
        "what u hear",
        "wave out mix"
    ];

    private sealed class StereoFloatFifo
    {
        private readonly object _lock = new();
        private readonly Queue<float> _queue = new(AudioPacketFloats * 8);

        public void Push(float[] stereoSamples)
        {
            lock (_lock)
            {
                for (int i = 0; i < stereoSamples.Length; i++)
                {
                    _queue.Enqueue(stereoSamples[i]);
                }
                while (_queue.Count > MaxFifoFloats)
                {
                    _queue.Dequeue();
                }
            }
        }

        public void PopInto(float[] dest)
        {
            lock (_lock)
            {
                int count = Math.Min(dest.Length, _queue.Count);
                for (int i = 0; i < count; i++)
                {
                    dest[i] = _queue.Dequeue();
                }
                if (count < dest.Length)
                {
                    Array.Clear(dest, count, dest.Length - count);
                }
            }
        }

        public void Clear()
        {
            lock (_lock) _queue.Clear();
        }
    }

    private sealed class MicInputChannel
    {
        public required WasapiRecorder Recorder { get; init; }
        public required WaveFormat Format { get; init; }
        public SteadyVoiceFilter Filter { get; } = new();
        public volatile float RmsEnvelope;
        public int LouderStreakPackets;
    }

    /// <summary>
    /// 100% non-pumping studio voice filter at 48 kHz (pure LTI EQ + fixed boost + memoryless C1 soft-limiter).
    /// Zero time-varying AGC, zero noise-gate pumping, zero spectral feedback collapse:
    /// 1) 4th-order 105 Hz Butterworth HPF (-24 dB/oct): removes laptop fan drone, AC hum, 50/60 Hz buzz, desk thumps
    /// 2) -2.5 dB peaking dip at 320 Hz: cuts boxy room/fan mud
    /// 3) +3.5 dB peaking boost at 2.6 kHz: brings human vocal clarity forward
    /// 4) 2nd-order 7.5 kHz Butterworth LPF (-12 dB/oct): strips high-frequency mic static/hiss
    /// 5) Fixed +10.1 dB (3.2x) loudness boost + instantaneous C1 soft-limiter (no attack/release pumping).
    /// </summary>
    private sealed class SteadyVoiceFilter
    {
        private readonly struct BiquadCoeffs
        {
            public readonly double B0, B1, B2, A1, A2;

            public BiquadCoeffs(double b0, double b1, double b2, double a1, double a2)
            {
                B0 = b0; B1 = b1; B2 = b2; A1 = a1; A2 = a2;
            }

            public static BiquadCoeffs HighPass(double fc, double q)
            {
                double w0 = 2.0 * Math.PI * fc / AudioSampleRate;
                double c = Math.Cos(w0);
                double alpha = Math.Sin(w0) / (2.0 * q);
                double a0 = 1.0 + alpha;
                return new BiquadCoeffs(
                    (1.0 + c) / (2.0 * a0),
                    -(1.0 + c) / a0,
                    (1.0 + c) / (2.0 * a0),
                    (-2.0 * c) / a0,
                    (1.0 - alpha) / a0);
            }

            public static BiquadCoeffs LowPass(double fc, double q)
            {
                double w0 = 2.0 * Math.PI * fc / AudioSampleRate;
                double c = Math.Cos(w0);
                double alpha = Math.Sin(w0) / (2.0 * q);
                double a0 = 1.0 + alpha;
                return new BiquadCoeffs(
                    (1.0 - c) / (2.0 * a0),
                    (1.0 - c) / a0,
                    (1.0 - c) / (2.0 * a0),
                    (-2.0 * c) / a0,
                    (1.0 - alpha) / a0);
            }

            public static BiquadCoeffs Peaking(double fc, double q, double gainDb)
            {
                double a = Math.Pow(10.0, gainDb / 40.0);
                double w0 = 2.0 * Math.PI * fc / AudioSampleRate;
                double c = Math.Cos(w0);
                double alpha = Math.Sin(w0) / (2.0 * q);
                double a0 = 1.0 + (alpha / a);
                return new BiquadCoeffs(
                    (1.0 + (alpha * a)) / a0,
                    (-2.0 * c) / a0,
                    (1.0 - (alpha * a)) / a0,
                    (-2.0 * c) / a0,
                    (1.0 - (alpha / a)) / a0);
            }
        }

        private struct BiquadState
        {
            private double _z1, _z2;

            public double Process(double x, in BiquadCoeffs c)
            {
                double y = (c.B0 * x) + _z1;
                _z1 = (c.B1 * x) - (c.A1 * y) + _z2;
                _z2 = (c.B2 * x) - (c.A2 * y);
                return y;
            }
        }

        private static readonly BiquadCoeffs Hpf1 = BiquadCoeffs.HighPass(105.0, 0.54119610);
        private static readonly BiquadCoeffs Hpf2 = BiquadCoeffs.HighPass(105.0, 1.30656296);
        private static readonly BiquadCoeffs DeMud = BiquadCoeffs.Peaking(320.0, 1.0, -2.5);
        private static readonly BiquadCoeffs Presence = BiquadCoeffs.Peaking(2600.0, 0.85, 3.5);
        private static readonly BiquadCoeffs HissLpf = BiquadCoeffs.LowPass(7500.0, 0.70710678);

        private const float FixedVoiceBoost = 3.2f; // Steady +10.1 dB gain (never fluctuates)

        private BiquadState _sHpf1, _sHpf2, _sDeMud, _sPresence, _sHissLpf;

        public float ProcessInPlace(float[] stereo48k)
        {
            int frames = stereo48k.Length / 2;
            if (frames <= 0) return 0f;

            // Detect single-channel XLR interface vs standard mono/stereo mic so voice stays centered at full level
            double sumL = 0, sumR = 0;
            for (int i = 0; i < frames; i++)
            {
                float l = stereo48k[i * 2];
                float r = stereo48k[(i * 2) + 1];
                sumL += l * l;
                sumR += r * r;
            }
            bool useLeftOnly = sumL > 1e-9 && sumR < sumL * 0.02;
            bool useRightOnly = sumR > 1e-9 && sumL < sumR * 0.02;

            double postFilterSumSq = 0;
            for (int i = 0; i < frames; i++)
            {
                int idx = i * 2;
                double x = useLeftOnly
                    ? stereo48k[idx]
                    : useRightOnly
                        ? stereo48k[idx + 1]
                        : 0.5 * (stereo48k[idx] + stereo48k[idx + 1]);

                x = _sHpf1.Process(x, in Hpf1);
                x = _sHpf2.Process(x, in Hpf2);
                x = _sDeMud.Process(x, in DeMud);
                x = _sPresence.Process(x, in Presence);
                x = _sHissLpf.Process(x, in HissLpf);

                postFilterSumSq += x * x;

                float boosted = SoftLimit((float)x * FixedVoiceBoost);
                stereo48k[idx] = boosted;
                stereo48k[idx + 1] = boosted;
            }

            return (float)Math.Sqrt(postFilterSumSq / frames);
        }
    }

    private CancellationTokenSource? _stopCts;
    private Task? _recordTask;
    private readonly Stopwatch _clock = new();
    private volatile bool _stopping;
    private long _stopElapsedMs;

    private WasapiRecorder? _systemAudioRecorder;
    private readonly List<MicInputChannel> _micChannels = [];
    private volatile MicInputChannel? _dominantMic;
    private long _dominantMicLastVoiceTick;
    private readonly StereoFloatFifo _systemFifo = new();
    private readonly StereoFloatFifo _micFifo = new();

    private readonly object _gdiLock = new();
    private IntPtr _screenDc;
    private IntPtr _captureDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private int _srcX, _srcY, _srcW, _srcH;
    private int _encW, _encH;
    private int _targetFps;
    private long _videoFrameIndex;
    private long _lastVideoTicks = -1;
    private long _audioPacketIndex;
    private bool _disposed;

    public bool IsRecording { get; private set; }
    public TimeSpan Elapsed => IsRecording ? _clock.Elapsed : TimeSpan.Zero;
    public string? LastOutputPath { get; private set; }
    public string? LastError { get; private set; }

    public static int ResolveTargetFps(ScreenRecordSettings cfg)
    {
        if (string.Equals(cfg.FpsMode, "30", StringComparison.OrdinalIgnoreCase)) return 30;
        if (string.Equals(cfg.FpsMode, "60", StringComparison.OrdinalIgnoreCase)) return 60;

        // Quality tier drives FPS by default: Low (15-18), Medium (19-40), High (41+)
        return cfg.CompressionQuality switch
        {
            "Low" => 18,
            "High" => 60,
            _ => 30
        };
    }

    public void Start(AppSettings settings, IntPtr anchorHwnd = default)
    {
        if (IsRecording) return;
        LastError = null;

        var recCfg = settings.ScreenRecord;
        string folder = string.IsNullOrWhiteSpace(recCfg.SaveLocation)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Recordings")
            : recCfg.SaveLocation;
        Directory.CreateDirectory(folder);

        string outputPath = Path.Combine(folder, $"Recording_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
        LastOutputPath = outputPath;

        _targetFps = ResolveTargetFps(recCfg);
        (int maxHeight, uint videoBitrate, uint audioBitrate) = recCfg.CompressionQuality switch
        {
            "Low" => (720, 2_500_000u, 128_000u),
            "High" => (2160, 12_000_000u, 192_000u),
            _ => (1080, 6_000_000u, 192_000u)
        };

        ResolveCaptureMonitorRect(anchorHwnd, out _srcX, out _srcY, out _srcW, out _srcH);
        ComputeScaledEvenSize(_srcW, _srcH, maxHeight, out _encW, out _encH);

        _stopping = false;
        _stopElapsedMs = 0;
        _videoFrameIndex = 0;
        _lastVideoTicks = -1;
        _audioPacketIndex = 0;
        _clock.Reset();
        _systemFifo.Clear();
        _micFifo.Clear();
        _stopCts = new CancellationTokenSource();

        InitGdiCaptureSurface();
        bool hasSystemAudio = recCfg.RecordSystemAudio && TryStartSystemAudioCapture();
        bool hasMicAudio = recCfg.RecordMicrophone && TryStartMicCapture(settings.VoiceToText.MicrophoneDevice);
        bool hasAudio = hasSystemAudio || hasMicAudio;

        IsRecording = true;
        _clock.Start();

        var ct = _stopCts.Token;
        _recordTask = Task.Run(() => RunMp4TranscodeAsync(
            outputPath, _encW, _encH, _targetFps, videoBitrate, audioBitrate,
            hasAudio, hasSystemAudio, hasMicAudio, ct));
    }

    public async Task<string?> StopAsync()
    {
        if (!IsRecording) return LastOutputPath;

        _stopElapsedMs = Math.Max(40, _clock.ElapsedMilliseconds);
        _stopping = true;
        try { _stopCts?.Cancel(); } catch { }

        StopAudioCaptures();

        if (_recordTask is not null)
        {
            try
            {
                await _recordTask.WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch { }
            _recordTask = null;
        }

        IsRecording = false;
        _clock.Stop();
        ReleaseGdiCaptureSurface();
        _stopCts?.Dispose();
        _stopCts = null;

        if (!string.IsNullOrEmpty(LastOutputPath) && (!File.Exists(LastOutputPath) || new FileInfo(LastOutputPath).Length == 0))
        {
            try { if (File.Exists(LastOutputPath)) File.Delete(LastOutputPath); } catch { }
            return null;
        }

        return LastOutputPath;
    }

    private static void ResolveCaptureMonitorRect(IntPtr anchorHwnd, out int x, out int y, out int w, out int h)
    {
        IntPtr hMon = anchorHwnd != IntPtr.Zero
            ? NativeMethods.MonitorFromWindow(anchorHwnd, NativeMethods.MONITOR_DEFAULTTONEAREST)
            : NativeMethods.MonitorFromWindow(NativeMethods.GetForegroundWindow(), NativeMethods.MONITOR_DEFAULTTONEAREST);

        if (hMon != IntPtr.Zero)
        {
            var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (NativeMethods.GetMonitorInfo(hMon, ref mi))
            {
                x = mi.rcMonitor.Left;
                y = mi.rcMonitor.Top;
                w = Math.Max(64, mi.rcMonitor.Right - mi.rcMonitor.Left);
                h = Math.Max(64, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
                return;
            }
        }

        x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        w = Math.Max(64, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
        h = Math.Max(64, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
    }

    private static void ComputeScaledEvenSize(int srcW, int srcH, int maxHeight, out int encW, out int encH)
    {
        double scale = srcH > maxHeight ? (double)maxHeight / srcH : 1.0;
        if (srcW * scale > 3840) scale = 3840.0 / srcW;
        encW = Math.Max(64, ((int)Math.Round(srcW * scale)) & ~1);
        encH = Math.Max(64, ((int)Math.Round(srcH * scale)) & ~1);
    }

    private void InitGdiCaptureSurface()
    {
        lock (_gdiLock)
        {
            ReleaseGdiCaptureSurfaceLocked();
            _screenDc = NativeMethods.GetDC(IntPtr.Zero);
            _captureDc = NativeMethods.CreateCompatibleDC(_screenDc);

            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = _encW,
                    biHeight = -_encH, // Negative height = top-down BGRA32 matching MF_MT_DEFAULT_STRIDE (+encW * 4)
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                }
            };

            _dibBitmap = NativeMethods.CreateDIBSection(_captureDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
            _oldBitmap = NativeMethods.SelectObject(_captureDc, _dibBitmap);

            if (_encW != _srcW || _encH != _srcH)
            {
                NativeMethods.SetStretchBltMode(_captureDc, _targetFps >= 45 ? NativeMethods.COLORONCOLOR : NativeMethods.HALFTONE);
                if (_targetFps < 45) NativeMethods.SetBrushOrgEx(_captureDc, 0, 0, IntPtr.Zero);
            }
        }
    }

    private void ReleaseGdiCaptureSurface()
    {
        lock (_gdiLock) ReleaseGdiCaptureSurfaceLocked();
    }

    private void ReleaseGdiCaptureSurfaceLocked()
    {
        if (_oldBitmap != IntPtr.Zero && _captureDc != IntPtr.Zero)
        {
            NativeMethods.SelectObject(_captureDc, _oldBitmap);
            _oldBitmap = IntPtr.Zero;
        }
        if (_dibBitmap != IntPtr.Zero)
        {
            NativeMethods.DeleteObject(_dibBitmap);
            _dibBitmap = IntPtr.Zero;
        }
        if (_captureDc != IntPtr.Zero)
        {
            NativeMethods.DeleteDC(_captureDc);
            _captureDc = IntPtr.Zero;
        }
        if (_screenDc != IntPtr.Zero)
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, _screenDc);
            _screenDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
    }

    private byte[]? CaptureFrameBgra32()
    {
        lock (_gdiLock)
        {
            if (_screenDc == IntPtr.Zero || _captureDc == IntPtr.Zero || _dibBits == IntPtr.Zero) return null;

            if (_encW == _srcW && _encH == _srcH)
            {
                NativeMethods.BitBlt(_captureDc, 0, 0, _encW, _encH, _screenDc, _srcX, _srcY, NativeMethods.SRCCOPY);
            }
            else
            {
                NativeMethods.StretchBlt(_captureDc, 0, 0, _encW, _encH, _screenDc, _srcX, _srcY, _srcW, _srcH, NativeMethods.SRCCOPY);
            }

            DrawCursorOnCaptureDc();

            int byteLen = _encW * _encH * 4;
            byte[] pixels = new byte[byteLen];
            Marshal.Copy(_dibBits, pixels, 0, byteLen);
            return pixels;
        }
    }

    private void DrawCursorOnCaptureDc()
    {
        var ci = new NativeMethods.CURSORINFO { cbSize = Marshal.SizeOf<NativeMethods.CURSORINFO>() };
        if (!NativeMethods.GetCursorInfo(ref ci)) return;
        if ((ci.flags & NativeMethods.CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;

        int hotX = 0, hotY = 0;
        if (NativeMethods.GetIconInfo(ci.hCursor, out var ii))
        {
            hotX = ii.xHotspot;
            hotY = ii.yHotspot;
            if (ii.hbmMask != IntPtr.Zero) NativeMethods.DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) NativeMethods.DeleteObject(ii.hbmColor);
        }

        int relX = ci.ptScreenPos.X - _srcX - hotX;
        int relY = ci.ptScreenPos.Y - _srcY - hotY;
        if (relX < -64 || relY < -64 || relX >= _srcW + 64 || relY >= _srcH + 64) return;

        double sx = (double)_encW / _srcW;
        double sy = (double)_encH / _srcH;
        int drawX = (int)Math.Round(relX * sx);
        int drawY = (int)Math.Round(relY * sy);
        int drawW = Math.Max(8, (int)Math.Round(32 * sx));
        int drawH = Math.Max(8, (int)Math.Round(32 * sy));

        NativeMethods.DrawIconEx(_captureDc, drawX, drawY, ci.hCursor, drawW, drawH, 0, IntPtr.Zero, NativeMethods.DI_NORMAL);
    }

    private bool TryStartSystemAudioCapture()
    {
        try
        {
            var recorder = new WasapiRecorderBuilder()
                .WithLoopbackCapture()
                .WithBufferLength(20)
                .Build();
            var fmt = recorder.WaveFormat;
            recorder.DataAvailable += (buf, flags, _, _) =>
            {
                if (_stopping || buf.IsEmpty) return;
                float[]? stereo = DecodeTo48kStereo(buf, flags, fmt, out _);
                if (stereo is not null) _systemFifo.Push(stereo);
            };
            recorder.StartRecording();
            _systemAudioRecorder = recorder;
            return true;
        }
        catch
        {
            _systemAudioRecorder = null;
            return false;
        }
    }

    private static bool IsExcludedLoopbackName(string friendlyName)
    {
        foreach (string kw in ExcludedLoopbackKeywords)
        {
            if (friendlyName.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private bool TryStartMicCapture(string? preferredMicName)
    {
        try
        {
            bool monitorAll = string.IsNullOrWhiteSpace(preferredMicName)
                || string.Equals(preferredMicName, "All active", StringComparison.OrdinalIgnoreCase)
                || string.Equals(preferredMicName, "Default Microphone", StringComparison.OrdinalIgnoreCase);

            var devices = new List<MMDevice>();
            using (var enumerator = new MMDeviceEnumerator())
            {
                if (monitorAll)
                {
                    string? defaultId = null;
                    try
                    {
                        var defDev = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                        if (!IsExcludedLoopbackName(defDev.FriendlyName))
                        {
                            devices.Add(defDev);
                            defaultId = defDev.ID;
                        }
                    }
                    catch { }

                    foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                    {
                        if (string.Equals(d.ID, defaultId, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!IsExcludedLoopbackName(d.FriendlyName)) devices.Add(d);
                    }
                    if (devices.Count == 0)
                    {
                        devices.Add(enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia));
                    }
                }
                else
                {
                    MMDevice? matched = null;
                    foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                    {
                        if (string.Equals(d.FriendlyName, preferredMicName, StringComparison.OrdinalIgnoreCase))
                        {
                            matched = d;
                            break;
                        }
                    }
                    matched ??= enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                    devices.Add(matched);
                }
            }

            foreach (var dev in devices)
            {
                TryAttachMicDevice(dev);
            }

            if (_micChannels.Count > 0)
            {
                _dominantMic = _micChannels[0];
                _dominantMicLastVoiceTick = Environment.TickCount64;
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private bool TryAttachMicDevice(MMDevice dev)
    {
        WasapiRecorder? recorder = null;
        try
        {
            // Capture raw shared-mode WASAPI (avoid Windows Communications APO AGC/AEC which causes loud-quiet-loud pumping)
            recorder = new WasapiRecorderBuilder()
                .WithDevice(dev)
                .WithBufferLength(20)
                .Build();

            var ch = new MicInputChannel { Recorder = recorder, Format = recorder.WaveFormat };
            recorder.DataAvailable += (buf, flags, _, _) =>
            {
                if (_stopping || buf.IsEmpty) return;
                float[]? stereo = DecodeTo48kStereo(buf, flags, ch.Format, out _);
                if (stereo is null) return;

                float voiceRms = ch.Filter.ProcessInPlace(stereo);
                ch.RmsEnvelope = (ch.RmsEnvelope * 0.94f) + (voiceRms * 0.06f);

                // Sticky active-mic selection prevents mid-sentence flipping when dual mics (laptop + headset) are active
                var dom = _dominantMic;
                long nowMs = Environment.TickCount64;
                if (ReferenceEquals(dom, ch))
                {
                    if (voiceRms > 0.004f) _dominantMicLastVoiceTick = nowMs;
                }
                else if (dom is null)
                {
                    _dominantMic = ch;
                    dom = ch;
                    _dominantMicLastVoiceTick = nowMs;
                }
                else
                {
                    bool domQuietLong = (nowMs - _dominantMicLastVoiceTick) >= 1000;
                    bool clearlyLouder = ch.RmsEnvelope > Math.Max(0.012f, dom.RmsEnvelope * 2.5f);
                    if (clearlyLouder) ch.LouderStreakPackets++;
                    else ch.LouderStreakPackets = 0;

                    if (clearlyLouder && (domQuietLong || ch.LouderStreakPackets >= 25))
                    {
                        _dominantMic = ch;
                        dom = ch;
                        _dominantMicLastVoiceTick = nowMs;
                        ch.LouderStreakPackets = 0;
                    }
                }

                if (ReferenceEquals(dom, ch))
                {
                    _micFifo.Push(stereo);
                }
            };

            recorder.StartRecording();
            _micChannels.Add(ch);
            return true;
        }
        catch
        {
            try { recorder?.Dispose(); } catch { }
            return false;
        }
    }

    private void StopAudioCaptures()
    {
        var sys = _systemAudioRecorder;
        _systemAudioRecorder = null;
        if (sys is not null)
        {
            try { sys.StopRecording(); sys.Dispose(); } catch { }
        }

        foreach (var ch in _micChannels)
        {
            try { ch.Recorder.StopRecording(); ch.Recorder.Dispose(); } catch { }
        }
        _micChannels.Clear();
        _dominantMic = null;
    }

    private static float[]? DecodeTo48kStereo(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, WaveFormat fmt, out float rms)
    {
        rms = 0f;
        int channels = Math.Max(1, fmt.Channels);
        int srcRate = Math.Max(8000, fmt.SampleRate);
        int bytesPerSample = Math.Max(2, fmt.BitsPerSample / 8);
        int frameBytes = bytesPerSample * channels;
        int frameCount = buffer.Length / frameBytes;
        if (frameCount <= 0) return null;

        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat
            || (fmt is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
        bool isSilent = (flags & AudioClientBufferFlags.Silent) != 0;

        float[] srcL = new float[frameCount];
        float[] srcR = new float[frameCount];
        double sumSq = 0;

        if (!isSilent)
        {
            for (int i = 0; i < frameCount; i++)
            {
                int offset = i * frameBytes;
                float l = 0f, r = 0f;

                if (channels == 1)
                {
                    float s0 = ReadSample(buffer, offset, bytesPerSample, isFloat);
                    l = s0;
                    r = s0;
                }
                else if (channels == 2)
                {
                    l = ReadSample(buffer, offset, bytesPerSample, isFloat);
                    r = ReadSample(buffer, offset + bytesPerSample, bytesPerSample, isFloat);
                }
                else if (channels >= 6)
                {
                    // Standard 5.1 / 7.1 ITU downmix to Stereo (gaming headsets, Dolby Atmos)
                    float fl = ReadSample(buffer, offset, bytesPerSample, isFloat);
                    float fr = ReadSample(buffer, offset + bytesPerSample, bytesPerSample, isFloat);
                    float fc = ReadSample(buffer, offset + (2 * bytesPerSample), bytesPerSample, isFloat);
                    float sl = ReadSample(buffer, offset + (4 * bytesPerSample), bytesPerSample, isFloat);
                    float sr = ReadSample(buffer, offset + (5 * bytesPerSample), bytesPerSample, isFloat);
                    l = fl + (0.707f * fc) + (0.707f * sl);
                    r = fr + (0.707f * fc) + (0.707f * sr);
                    if (channels >= 8)
                    {
                        l += 0.5f * ReadSample(buffer, offset + (6 * bytesPerSample), bytesPerSample, isFloat);
                        r += 0.5f * ReadSample(buffer, offset + (7 * bytesPerSample), bytesPerSample, isFloat);
                    }
                    l = Math.Clamp(l, -1f, 1f);
                    r = Math.Clamp(r, -1f, 1f);
                }
                else
                {
                    int lc = 0, rc = 0;
                    for (int c = 0; c < channels; c++)
                    {
                        float s = ReadSample(buffer, offset + (c * bytesPerSample), bytesPerSample, isFloat);
                        if ((c & 1) == 0) { l += s; lc++; }
                        else { r += s; rc++; }
                    }
                    if (lc > 0) l /= lc;
                    if (rc > 0) r /= rc;
                }

                srcL[i] = l;
                srcR[i] = r;
                sumSq += 0.5 * ((l * l) + (r * r));
            }
            rms = (float)Math.Sqrt(sumSq / frameCount);
        }

        if (srcRate == AudioSampleRate)
        {
            float[] exact = new float[frameCount * 2];
            for (int i = 0; i < frameCount; i++)
            {
                exact[i * 2] = srcL[i];
                exact[(i * 2) + 1] = srcR[i];
            }
            return exact;
        }

        double ratio = srcRate / (double)AudioSampleRate;
        int outFrames = Math.Max(1, (int)Math.Round(frameCount / ratio));
        float[] resampled = new float[outFrames * 2];
        for (int i = 0; i < outFrames; i++)
        {
            double pos = i * ratio;
            int i0 = Math.Min(frameCount - 1, (int)pos);
            int i1 = Math.Min(frameCount - 1, i0 + 1);
            float frac = (float)(pos - i0);
            resampled[i * 2] = srcL[i0] + ((srcL[i1] - srcL[i0]) * frac);
            resampled[(i * 2) + 1] = srcR[i0] + ((srcR[i1] - srcR[i0]) * frac);
        }
        return resampled;
    }

    private static float ReadSample(ReadOnlySpan<byte> buf, int pos, int bytesPerSample, bool isFloat)
    {
        var slice = buf.Slice(pos, bytesPerSample);
        return bytesPerSample switch
        {
            4 when isFloat => BinaryPrimitives.ReadSingleLittleEndian(slice),
            4 => BinaryPrimitives.ReadInt32LittleEndian(slice) / 2147483648f,
            3 => ((slice[0] | (slice[1] << 8) | ((sbyte)slice[2] << 16)) / 8388608f),
            2 => BinaryPrimitives.ReadInt16LittleEndian(slice) / 32768f,
            _ => 0f
        };
    }

    private static float SoftLimit(float x)
    {
        const float knee = 0.78f;
        const float head = 1.0f - knee;
        float a = MathF.Abs(x);
        if (a <= knee) return x;
        float limited = knee + (head * MathF.Tanh((a - knee) / head));
        return x < 0f ? -limited : limited;
    }

    private byte[] MixNextAudioPacket(bool hasSys, bool hasMic)
    {
        float[]? sysBuf = hasSys ? new float[AudioPacketFloats] : null;
        float[]? micBuf = hasMic ? new float[AudioPacketFloats] : null;
        if (sysBuf is not null) _systemFifo.PopInto(sysBuf);
        if (micBuf is not null) _micFifo.PopInto(micBuf);

        // Mic is boosted at constant gain by SteadyVoiceFilter; gently balance system audio when both are active
        float sysGain = (hasSys && hasMic) ? 0.72f : 1.0f;
        float micGain = 1.0f;

        byte[] pcmBytes = new byte[AudioPacketBytes];
        for (int i = 0; i < AudioPacketFloats; i++)
        {
            float sample = 0f;
            if (sysBuf is not null) sample += sysBuf[i] * sysGain;
            if (micBuf is not null) sample += micBuf[i] * micGain;

            // Smooth C1 soft-limiter prevents harsh digital clipping when loud desktop sound + mic overlap
            sample = Math.Clamp(SoftLimit(sample), -1.0f, 1.0f);
            short pcm16 = (short)Math.Round(sample * 32767.0f);
            BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(i * 2, 2), pcm16);
        }
        return pcmBytes;
    }

    private async Task RunMp4TranscodeAsync(
        string outputPath,
        int encW,
        int encH,
        int targetFps,
        uint videoBitrate,
        uint audioBitrate,
        bool hasAudio,
        bool hasSysAudio,
        bool hasMicAudio,
        CancellationToken stopCt)
    {
        try
        {
            var videoProps = VideoEncodingProperties.CreateUncompressed(
                MediaEncodingSubtypes.Bgra8, (uint)encW, (uint)encH);
            videoProps.FrameRate.Numerator = (uint)targetFps;
            videoProps.FrameRate.Denominator = 1;
            videoProps.PixelAspectRatio.Numerator = 1;
            videoProps.PixelAspectRatio.Denominator = 1;
            videoProps.Properties[MfMtDefaultStride] = (uint)(encW * 4); // Explicit top-down stride
            var videoDesc = new VideoStreamDescriptor(videoProps);

            AudioStreamDescriptor? audioDesc = null;
            if (hasAudio)
            {
                var audioProps = AudioEncodingProperties.CreatePcm(AudioSampleRate, AudioChannels, AudioBitsPerSample);
                audioDesc = new AudioStreamDescriptor(audioProps);
            }

            var mss = audioDesc is not null
                ? new MediaStreamSource(videoDesc, audioDesc)
                : new MediaStreamSource(videoDesc);
            mss.BufferTime = TimeSpan.Zero;
            mss.CanSeek = false;

            mss.Starting += (_, args) =>
            {
                _systemFifo.Clear();
                _micFifo.Clear();
                _clock.Restart();
                args.Request.SetActualStartPosition(TimeSpan.Zero);
            };

            mss.SampleRequested += (sender, args) =>
            {
                var req = args.Request;
                var deferral = req.GetDeferral();

                if (req.StreamDescriptor is VideoStreamDescriptor)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            long targetTicks = _videoFrameIndex * TimeSpan.TicksPerSecond / targetFps;
                            long waitTicks = targetTicks - _clock.Elapsed.Ticks;
                            if (waitTicks > 15_000 && !_stopping)
                            {
                                int waitMs = (int)(waitTicks / TimeSpan.TicksPerMillisecond);
                                if (waitMs > 0)
                                {
                                    try { await Task.Delay(waitMs, stopCt); } catch (OperationCanceledException) { }
                                }
                            }

                            if (_stopping)
                            {
                                req.Sample = null;
                                return;
                            }

                            byte[]? frameBytes = CaptureFrameBgra32();
                            if (frameBytes is null || _stopping)
                            {
                                req.Sample = null;
                                return;
                            }

                            long tsTicks = _videoFrameIndex == 0 ? 0 : _clock.Elapsed.Ticks;
                            if (tsTicks <= _lastVideoTicks) tsTicks = _lastVideoTicks + 10_000;
                            _lastVideoTicks = tsTicks;
                            _videoFrameIndex++;

                            var sample = MediaStreamSample.CreateFromBuffer(frameBytes.AsBuffer(), TimeSpan.FromTicks(tsTicks));
                            sample.Duration = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / targetFps);
                            sample.KeyFrame = (_videoFrameIndex % targetFps) == 1;
                            req.Sample = sample;
                        }
                        catch
                        {
                            req.Sample = null;
                        }
                        finally
                        {
                            deferral.Complete();
                        }
                    });
                }
                else if (audioDesc is not null && req.StreamDescriptor is AudioStreamDescriptor)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            long pktMs = _audioPacketIndex * AudioPacketMs;
                            long targetEndMs = pktMs + AudioPacketMs;
                            long waitMs = targetEndMs - _clock.ElapsedMilliseconds;
                            if (waitMs > 1 && !_stopping)
                            {
                                try { await Task.Delay((int)waitMs, stopCt); } catch (OperationCanceledException) { }
                            }

                            if (_stopping && (_audioPacketIndex == 0 || pktMs >= _stopElapsedMs))
                            {
                                req.Sample = null;
                                return;
                            }

                            byte[] pcmBytes = MixNextAudioPacket(hasSysAudio, hasMicAudio);
                            _audioPacketIndex++;

                            var sample = MediaStreamSample.CreateFromBuffer(pcmBytes.AsBuffer(), TimeSpan.FromMilliseconds(pktMs));
                            sample.Duration = TimeSpan.FromMilliseconds(AudioPacketMs);
                            req.Sample = sample;
                        }
                        catch
                        {
                            req.Sample = null;
                        }
                        finally
                        {
                            deferral.Complete();
                        }
                    });
                }
                else
                {
                    req.Sample = null;
                    deferral.Complete();
                }
            };

            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Video.Width = (uint)encW;
            profile.Video.Height = (uint)encH;
            profile.Video.Bitrate = videoBitrate;
            profile.Video.FrameRate.Numerator = (uint)targetFps;
            profile.Video.FrameRate.Denominator = 1;
            profile.Video.PixelAspectRatio.Numerator = 1;
            profile.Video.PixelAspectRatio.Denominator = 1;
            profile.Audio = hasAudio
                ? AudioEncodingProperties.CreateAac(AudioSampleRate, AudioChannels, audioBitrate)
                : null;

            using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            using var randomStream = fs.AsRandomAccessStream();

            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
            var prep = await transcoder.PrepareMediaStreamSourceTranscodeAsync(mss, randomStream, profile);
            if (!prep.CanTranscode)
            {
                transcoder.HardwareAccelerationEnabled = false;
                prep = await transcoder.PrepareMediaStreamSourceTranscodeAsync(mss, randomStream, profile);
            }

            if (!prep.CanTranscode)
            {
                LastError = $"Encoder unavailable ({prep.FailureReason})";
                return;
            }

            await prep.TranscodeAsync();
            await randomStream.FlushAsync();
            fs.Flush();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping = true;
        try { _stopCts?.Cancel(); } catch { }
        StopAudioCaptures();
        ReleaseGdiCaptureSurface();
        _stopCts?.Dispose();
    }
}
