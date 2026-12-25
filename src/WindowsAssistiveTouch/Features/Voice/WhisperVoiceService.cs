using System.Buffers.Binary;
using System.IO;
using System.Net.Http;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Whisper.net;
using WindowsAssistiveTouch.Storage;

namespace WindowsAssistiveTouch.Features.Voice;

/// <summary>
/// 100% offline Whisper.net (ggml-tiny.bin, ~75 MB) live voice-to-text engine
/// using Windows Core Audio (WasapiRecorder) + real-time linear resampling to 16kHz Mono
/// + automatic Voice Activity Detection (VAD) chunking.
/// </summary>
public sealed class WhisperVoiceService : IDisposable
{
    public const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-tiny.bin";
    public const string ModelFileName = "ggml-tiny.bin";

    private const float SpeechRmsThreshold = 0.0015f;
    private const int SilenceFlushMs = 450;
    private const int MaxChunkSamples = 16000 * 2; // Stream every ~2s for real-time dictation
    private const int MinChunkSamples = 16000 / 3;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;
    private string? _processorLang;
    private WasapiRecorder? _capture;
    private WaveFormat? _captureFormat;
    private readonly List<float> _pcmBuffer = [];
    private readonly object _bufLock = new();
    private readonly SemaphoreSlim _transcribeLock = new(1, 1);

    private bool _hasSpeechInBuffer;
    private int _silenceMs;
    private long _lastChunkTick;
    private bool _disposed;

    public bool IsListening { get; private set; }
    public string ActiveDeviceName { get; private set; } = "Default Microphone";
    public event Action<string>? TranscribedText;
    public event Action<string>? StatusChanged;
    public event Action<double>? MicLevelChanged;

    public static string ModelPath
    {
        get
        {
            Directory.CreateDirectory(AppPaths.VoskModelsDir);
            return Path.Combine(AppPaths.VoskModelsDir, ModelFileName);
        }
    }

    public static bool IsModelInstalled()
    {
        return File.Exists(ModelPath) && new FileInfo(ModelPath).Length > 10_000_000;
    }

    public static string GetInstalledSizeLabel()
    {
        if (!IsModelInstalled()) return "~75 MB offline (ID & EN)";
        double mb = new FileInfo(ModelPath).Length / (1024.0 * 1024.0);
        return $"Installed · {mb:0.0} MB (ID & EN)";
    }

    public static void DeleteModel()
    {
        if (File.Exists(ModelPath))
        {
            File.Delete(ModelPath);
        }
    }

    public static IReadOnlyList<string> GetMicrophones()
    {
        var list = new List<string>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                list.Add(dev.FriendlyName);
            }
        }
        catch { }
        return list;
    }

    public static async Task DownloadModelAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        string dest = ModelPath;
        string tmp = dest + ".part";

        using (var resp = await Http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None);

            byte[] buf = new byte[65536];
            long readTotal = 0;
            int read;
            while ((read = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, read), ct);
                readTotal += read;
                if (total.HasValue && total.Value > 0)
                {
                    progress?.Report(Math.Clamp((double)readTotal / total.Value, 0, 1));
                }
            }
        }

        File.Move(tmp, dest, overwrite: true);
        progress?.Report(1.0);
    }

    public void Start(string language, string? preferredMicName = null)
    {
        if (IsListening) return;
        if (!IsModelInstalled())
        {
            throw new FileNotFoundException("Whisper model not downloaded yet.");
        }

        string langCode = string.Equals(language, "Indonesia", StringComparison.OrdinalIgnoreCase) ? "id" : "en";

        _factory ??= WhisperFactory.FromPath(ModelPath);
        if (_processor is null || _processorLang != langCode)
        {
            _processor?.Dispose();
            _processor = _factory.CreateBuilder()
                .WithLanguage(langCode)
                .Build();
            _processorLang = langCode;
        }

        lock (_bufLock)
        {
            _pcmBuffer.Clear();
            _hasSpeechInBuffer = false;
            _silenceMs = 0;
        }

        MMDevice? device = null;
        using (var enumerator = new MMDeviceEnumerator())
        {
            if (!string.IsNullOrWhiteSpace(preferredMicName) && preferredMicName != "Default Microphone")
            {
                foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                {
                    if (string.Equals(d.FriendlyName, preferredMicName, StringComparison.OrdinalIgnoreCase))
                    {
                        device = d;
                        break;
                    }
                }
            }
            device ??= enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
        }

        ActiveDeviceName = device.FriendlyName;
        bool isMuted = false;
        try { isMuted = device.AudioEndpointVolume.Mute; } catch { }

        _capture = new WasapiRecorderBuilder()
            .WithDevice(device)
            .Build();
        _captureFormat = _capture.WaveFormat;
        _lastChunkTick = Environment.TickCount64;
        _capture.DataAvailable += OnAudioData;
        _capture.RecordingStopped += (_, args) =>
        {
            if (args.Exception is not null)
            {
                IsListening = false;
                StatusChanged?.Invoke($"Mic error: {args.Exception.Message}");
            }
        };
        _capture.StartRecording();
        IsListening = true;
        StatusChanged?.Invoke(isMuted
            ? $"Mic is muted in Windows ({ActiveDeviceName})"
            : $"Listening ({ActiveDeviceName})");
    }

    public async Task StopAndTranscribeAsync()
    {
        if (!IsListening && _capture is null) return;
        IsListening = false;

        try
        {
            _capture?.StopRecording();
            _capture?.Dispose();
        }
        catch { }
        _capture = null;
        MicLevelChanged?.Invoke(0);

        float[]? remaining = null;
        lock (_bufLock)
        {
            if (_hasSpeechInBuffer && _pcmBuffer.Count >= MinChunkSamples)
            {
                remaining = _pcmBuffer.ToArray();
            }
            _pcmBuffer.Clear();
            _hasSpeechInBuffer = false;
            _silenceMs = 0;
        }

        if (remaining is not null)
        {
            await TranscribeChunkAsync(remaining);
        }
        StatusChanged?.Invoke("Ready");
    }

    private void OnAudioData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        if (!IsListening || buffer.IsEmpty || _captureFormat is null) return;

        // Decode WASAPI capture (IEEE Float 32-bit, PCM 16-bit, or PCM 32-bit Int) -> Mono float[]
        int channels = Math.Max(1, _captureFormat.Channels);
        int srcRate = Math.Max(8000, _captureFormat.SampleRate);
        bool isFloat = _captureFormat.Encoding == WaveFormatEncoding.IeeeFloat
            || (_captureFormat is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
        int bytesPerSample = Math.Max(2, _captureFormat.BitsPerSample / 8);
        int frameBytes = bytesPerSample * channels;
        int frameCount = buffer.Length / frameBytes;
        if (frameCount <= 0) return;

        float[] mono = new float[frameCount];
        double sumSq = 0;
        bool isSilent = (flags & AudioClientBufferFlags.Silent) != 0;

        if (!isSilent)
        {
            for (int i = 0; i < frameCount; i++)
            {
                int offset = i * frameBytes;
                float sumCh = 0;
                for (int c = 0; c < channels; c++)
                {
                    int pos = offset + c * bytesPerSample;
                    ReadOnlySpan<byte> slice = buffer.Slice(pos, bytesPerSample);
                    float sample = bytesPerSample switch
                    {
                        4 when isFloat => BinaryPrimitives.ReadSingleLittleEndian(slice),
                        4 => BinaryPrimitives.ReadInt32LittleEndian(slice) / 2147483648f,
                        2 => BinaryPrimitives.ReadInt16LittleEndian(slice) / 32768f,
                        _ => 0f
                    };
                    sumCh += sample;
                }
                float m = sumCh / channels;
                mono[i] = m;
                sumSq += m * m;
            }
        }

        float rms = (float)Math.Sqrt(sumSq / frameCount);
        // High-sensitivity curve so even soft laptop mic speech animates the 4 bars snappily
        MicLevelChanged?.Invoke(Math.Clamp(Math.Sqrt(rms) * 4.2, 0, 1));

        // Linear downsample to 16000 Hz for Whisper
        double ratio = srcRate / 16000.0;
        int outCount = Math.Max(1, (int)(frameCount / ratio));
        float[] resampled = new float[outCount];
        for (int i = 0; i < outCount; i++)
        {
            double srcIdx = i * ratio;
            int idx0 = Math.Min(frameCount - 1, (int)srcIdx);
            int idx1 = Math.Min(frameCount - 1, idx0 + 1);
            float frac = (float)(srcIdx - idx0);
            resampled[i] = mono[idx0] + (mono[idx1] - mono[idx0]) * frac;
        }

        long now = Environment.TickCount64;
        int dtMs = (int)Math.Clamp(now - _lastChunkTick, 10, 500);
        _lastChunkTick = now;

        float[]? chunkToTranscribe = null;
        lock (_bufLock)
        {
            _pcmBuffer.AddRange(resampled);

            if (rms >= SpeechRmsThreshold)
            {
                _hasSpeechInBuffer = true;
                _silenceMs = 0;
            }
            else if (_hasSpeechInBuffer)
            {
                _silenceMs += dtMs;
            }
            else if (_pcmBuffer.Count > 16000)
            {
                _pcmBuffer.RemoveRange(0, _pcmBuffer.Count - 8000);
            }

            if (_hasSpeechInBuffer &&
                ((_silenceMs >= SilenceFlushMs && _pcmBuffer.Count >= MinChunkSamples) ||
                 _pcmBuffer.Count >= MaxChunkSamples))
            {
                chunkToTranscribe = _pcmBuffer.ToArray();
                _pcmBuffer.Clear();
                _hasSpeechInBuffer = false;
                _silenceMs = 0;
            }
        }

        if (chunkToTranscribe is not null)
        {
            _ = TranscribeChunkAsync(chunkToTranscribe);
        }
    }

    private async Task TranscribeChunkAsync(float[] samples)
    {
        if (_disposed || _processor is null) return;
        await _transcribeLock.WaitAsync();
        try
        {
            // Auto-Gain (AGC) normalize quiet laptop mic audio before feeding Whisper
            float peak = 0;
            for (int i = 0; i < samples.Length; i++)
            {
                float a = Math.Abs(samples[i]);
                if (a > peak) peak = a;
            }
            if (peak > 0.001f && peak < 0.7f)
            {
                float gain = Math.Min(14.0f, 0.75f / peak);
                for (int i = 0; i < samples.Length; i++)
                {
                    samples[i] = Math.Clamp(samples[i] * gain, -1.0f, 1.0f);
                }
            }

            StatusChanged?.Invoke("Transcribing…");
            var sb = new StringBuilder();
            await foreach (var seg in _processor.ProcessAsync(samples))
            {
                string chunk = seg.Text.Trim();
                if (!string.IsNullOrEmpty(chunk) && !chunk.StartsWith('[') && !chunk.StartsWith('('))
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(chunk);
                }
            }

            string final = sb.ToString().Trim();
            if (!string.IsNullOrEmpty(final))
            {
                TranscribedText?.Invoke(final);
            }
            else if (IsListening)
            {
                StatusChanged?.Invoke($"Listening ({ActiveDeviceName})");
            }
        }
        catch { }
        finally
        {
            _transcribeLock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsListening = false;
        try { _capture?.StopRecording(); _capture?.Dispose(); } catch { }
        _processor?.Dispose();
        _factory?.Dispose();
        _transcribeLock.Dispose();
    }
}
