using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Whisper.net;
using Whisper.net.LibraryLoader;
using Orby.Storage;

namespace Orby.Features.Voice;

public readonly record struct WhisperModelInfo(
    string QualityKey,
    string FileName,
    string Url,
    string EstimatedSizeLabel,
    long MinValidBytes);

/// <summary>
/// 100% offline Whisper.net live voice-to-text engine with:
/// - Simultaneous multi-microphone monitoring (built-in + external active mics) with automatic active-speaker locking
/// - Pre-gained Silero neural Voice Activity Detection (sensitive to soft human voice, ignores keyboard/mouse/fan/AC)
/// - Fast partial-context greedy decoding, anti-hallucination filtering, and instant session cancellation.
/// </summary>
public sealed class WhisperVoiceService : IDisposable
{
    public const string AllActiveDevicesKey = "All active";
    public const string LegacyDefaultMicKey = "Default Microphone";

    public const string VadModelUrl = "https://huggingface.co/ggml-org/whisper-vad/resolve/main/ggml-silero-v5.1.2.bin";
    public const string VadModelFileName = "ggml-silero-v5.1.2.bin";
    private const string LegacyTinyFileName = "ggml-tiny.bin";

    private static readonly WhisperModelInfo FastModel = new(
        "Fast",
        "ggml-base-q5_1.bin",
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base-q5_1.bin",
        "~60 MB",
        30_000_000L);

    private static readonly WhisperModelInfo BalancedModel = new(
        "Balanced",
        "ggml-small-q5_1.bin",
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin",
        "~190 MB",
        100_000_000L);

    private static readonly WhisperModelInfo AccurateModel = new(
        "Accurate",
        "ggml-large-v3-turbo-q5_0.bin",
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin",
        "~574 MB",
        300_000_000L);

    // Streaming & Silero VAD parameters
    private const int SampleRate = 16000;
    private const int VadStepSamples = 2560; // 160ms probe step
    private const int VadWindowSamples = 8192; // 512ms = 16 x 512 Silero frames
    private const int PreRollSamples = SampleRate * 480 / 1000; // 480ms pre-roll so soft initial consonants (n/m/h/s) never clip
    private const int MinChunkSamples = SampleRate * 240 / 1000; // 240ms min utterance
    private const int MidClauseSamples = SampleRate * 4; // 4.0s before early clause flush on natural pause
    private const int MaxChunkSamples = SampleRate * 8; // 8.0s max chunk for full sentence context
    private const int EndOfSpeechSilenceMs = 450; // Clean sentence-end flush without chopping mid-word
    private const int MidClauseSilenceMs = 340; // Stream long sentences at natural pauses
    private const int MaxTokensPerChunk = 128;

    // Sensitive pre-VAD boost so soft/far laptop mics still reach Silero's ideal speech dynamic range
    private const float VadMinPeakFloor = 0.0018f;
    private const float VadTargetPeak = 0.35f;
    private const float VadMaxBoost = 10.0f;

    // Fallback bandpass RMS thresholds (only used if offline & Silero VAD .bin isn't cached yet)
    private const float FallbackMinStartRms = 0.005f;
    private const float FallbackMinKeepRms = 0.003f;

    private static readonly string[] ExcludedLoopbackKeywords =
    [
        "stereo mix",
        "what u hear",
        "wave out mix"
    ];

    private static readonly HashSet<string> AlwaysBlockedHallucinations = new(StringComparer.OrdinalIgnoreCase)
    {
        "terima kasih sudah menonton",
        "terima kasih telah menonton",
        "terima kasih banyak sudah menonton",
        "jangan lupa subscribe",
        "jangan lupa like dan subscribe",
        "thank you for watching",
        "thanks for watching",
        "subtitles by",
        "amara.org",
        "mbc",
        "mbc news",
        "..."
    };

    private static readonly HashSet<string> LowConfidenceHallucinations = new(StringComparer.OrdinalIgnoreCase)
    {
        "terima kasih",
        "terima kasih banyak",
        "thank you",
        "thanks",
        "you",
        "hmm",
        "hm"
    };

    private sealed class MicChannel
    {
        public required string DeviceName { get; init; }
        public required WasapiRecorder Capture { get; init; }
        public required WaveFormat Format { get; init; }
        public bool IsMuted { get; init; }

        public readonly object IncomingLock = new();
        public readonly List<float> IncomingAudio = [];
        public readonly List<float> Staging = new(VadStepSamples * 2);
        public readonly float[] VadRing = new float[VadWindowSamples];
        public int RingFill;

        public readonly object BufferLock = new();
        public readonly List<float> PcmBuffer = [];
        public bool HasSpeech;
        public int SilenceMs;
        public int UtteranceAgeMs;
        public volatile bool VoiceActive;
        public float VoiceScore;

        // 2nd-order Butterworth 7kHz anti-aliasing filter state for clean downsampling to 16kHz
        public bool AaInitialized;
        public double AaB0, AaB1, AaB2, AaA1, AaA2, AaZ1, AaZ2;

        // Offline fallback DSP state (per-channel)
        public float FallbackNoiseFloor = 0.003f;
        public float BpHpPrevIn;
        public float BpHpPrevOut;
        public float BpLpPrevOut;
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };
    private static event Action<string>? ModelRemoved;

    public static string? LastLoadedBackendLabel { get; private set; }

    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;
    private string? _loadedModelPath;
    private string? _processorLang;
    private volatile string _requestedLang = "auto";

    private WhisperVadFactory? _vadFactory;
    private WhisperVadProcessor? _vadProcessor;
    private readonly object _vadLock = new();

    private readonly List<MicChannel> _channels = [];
    private volatile MicChannel? _activeChannel;
    private readonly SemaphoreSlim _audioSignal = new(0, 1);

    private readonly object _sessionLock = new();
    private readonly SemaphoreSlim _transcribeLock = new(1, 1);

    private long _sessionGen;
    private CancellationTokenSource? _sessionCts;
    private bool _disposed;

    public bool IsListening { get; private set; }
    public bool IsEngineLoaded => _factory is not null && _processor is not null;
    public long CurrentSessionGen => Volatile.Read(ref _sessionGen);
    public long LastTranscribeMs { get; private set; }
    public string ActiveDeviceName { get; private set; } = AllActiveDevicesKey;
    public event Action<string>? TranscribedText;
    public event Action<string>? StatusChanged;
    public event Action<double>? MicLevelChanged;

    public WhisperVoiceService()
    {
        ModelRemoved += OnModelRemoved;
    }

    public static bool IsAllActiveSelection(string? preferredMicName) =>
        string.IsNullOrWhiteSpace(preferredMicName)
        || string.Equals(preferredMicName, AllActiveDevicesKey, StringComparison.OrdinalIgnoreCase)
        || string.Equals(preferredMicName, LegacyDefaultMicKey, StringComparison.OrdinalIgnoreCase);

    public static WhisperModelInfo GetModelInfo(string? quality) => quality switch
    {
        var q when string.Equals(q, "Fast", StringComparison.OrdinalIgnoreCase) => FastModel,
        var q when string.Equals(q, "Balanced", StringComparison.OrdinalIgnoreCase) => BalancedModel,
        _ => AccurateModel
    };

    public static string GetModelPath(string? quality)
    {
        Directory.CreateDirectory(AppPaths.VoiceModelsDir);
        return Path.Combine(AppPaths.VoiceModelsDir, GetModelInfo(quality).FileName);
    }

    public static string VadModelPath
    {
        get
        {
            Directory.CreateDirectory(AppPaths.VoiceModelsDir);
            return Path.Combine(AppPaths.VoiceModelsDir, VadModelFileName);
        }
    }

    public static bool IsModelInstalled(string? quality)
    {
        var info = GetModelInfo(quality);
        string path = GetModelPath(quality);
        return File.Exists(path) && new FileInfo(path).Length > info.MinValidBytes;
    }

    public static bool IsVadModelInstalled()
    {
        return File.Exists(VadModelPath) && new FileInfo(VadModelPath).Length > 200_000;
    }

    public static void DeleteModel(string? quality)
    {
        string path = GetModelPath(quality);
        ModelRemoved?.Invoke(path);
        try
        {
            if (File.Exists(path)) File.Delete(path);
            string legacyPath = Path.Combine(AppPaths.VoiceModelsDir, LegacyTinyFileName);
            if (File.Exists(legacyPath)) File.Delete(legacyPath);
        }
        catch { }
    }

    private static bool IsExcludedLoopbackName(string friendlyName)
    {
        foreach (string kw in ExcludedLoopbackKeywords)
        {
            if (friendlyName.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static IReadOnlyList<string> GetMicrophones()
    {
        var list = new List<string>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                if (!IsExcludedLoopbackName(dev.FriendlyName))
                {
                    list.Add(dev.FriendlyName);
                }
            }
        }
        catch { }
        return list;
    }

    public static async Task EnsureVadModelAsync(CancellationToken ct = default)
    {
        if (IsVadModelInstalled()) return;
        string dest = VadModelPath;
        string tmp = dest + ".part";
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

        try
        {
            using (var resp = await Http.GetAsync(VadModelUrl, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(timeoutCts.Token);
                await using var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None);
                await src.CopyToAsync(dst, timeoutCts.Token);
            }
            File.Move(tmp, dest, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public static async Task DownloadModelAsync(string? quality, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var info = GetModelInfo(quality);
        string dest = GetModelPath(quality);
        string tmp = dest + ".part";

        try
        {
            using (var resp = await Http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct))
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
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }

        await EnsureVadModelAsync(ct);

        try
        {
            string legacyPath = Path.Combine(AppPaths.VoiceModelsDir, LegacyTinyFileName);
            if (File.Exists(legacyPath)) File.Delete(legacyPath);
        }
        catch { }
        progress?.Report(1.0);
    }

    private static string NormalizeLanguageCode(string language) => language switch
    {
        var l when string.Equals(l, "Indonesia", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(l, "Indonesian", StringComparison.OrdinalIgnoreCase) => "id",
        var l when string.Equals(l, "English", StringComparison.OrdinalIgnoreCase) => "en",
        _ => "auto"
    };

    public void UpdateLanguage(string language)
    {
        _requestedLang = NormalizeLanguageCode(language);
    }

    public bool IsModelLoaded(string? quality)
    {
        string targetPath = GetModelPath(quality);
        return _factory is not null
            && _processor is not null
            && string.Equals(_loadedModelPath, targetPath, StringComparison.OrdinalIgnoreCase);
    }

    public async Task StartAsync(string language, string? modelQuality = null, string? preferredMicName = null)
    {
        if (IsListening) return;
        if (!IsModelInstalled(modelQuality))
        {
            throw new FileNotFoundException("Whisper model not downloaded yet.");
        }

        string langCode = NormalizeLanguageCode(language);
        string targetPath = GetModelPath(modelQuality);
        _requestedLang = langCode;

        long myGen;
        CancellationToken myCt;
        lock (_sessionLock)
        {
            _sessionCts?.Cancel();
            myGen = Interlocked.Increment(ref _sessionGen);
            _sessionCts = new CancellationTokenSource();
            myCt = _sessionCts.Token;
        }

        bool needReloadFactory = _factory is null
            || !string.Equals(_loadedModelPath, targetPath, StringComparison.OrdinalIgnoreCase);
        bool needVadInit = _vadProcessor is null;

        if (needReloadFactory || _processor is null || _processorLang != langCode || needVadInit)
        {
            StatusChanged?.Invoke(needReloadFactory ? "Loading model…" : "Starting…");
            try
            {
                if (!IsVadModelInstalled())
                {
                    await EnsureVadModelAsync(myCt);
                }

                await Task.Run(async () =>
                {
                    await _transcribeLock.WaitAsync(myCt);
                    try
                    {
                        myCt.ThrowIfCancellationRequested();
                        if (needReloadFactory)
                        {
                            _processor?.Dispose();
                            _processor = null;
                            _processorLang = null;
                            _factory?.Dispose();
                            _factory = CreateFactorySafe(targetPath);
                            _loadedModelPath = targetPath;
                            UpdateLoadedBackendLabel();
                        }
                        if (_processor is null || _processorLang != langCode)
                        {
                            RebuildProcessorLocked(langCode);
                        }
                        EnsureVadLoadedSafe();
                    }
                    finally
                    {
                        _transcribeLock.Release();
                    }
                }, myCt);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (_disposed || myCt.IsCancellationRequested || myGen != Volatile.Read(ref _sessionGen)) return;

        bool monitorAll = IsAllActiveSelection(preferredMicName);
        var devices = new List<MMDevice>();
        using (var enumerator = new MMDeviceEnumerator())
        {
            if (monitorAll)
            {
                foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                {
                    if (!IsExcludedLoopbackName(d.FriendlyName))
                    {
                        devices.Add(d);
                    }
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

        if (_disposed || myCt.IsCancellationRequested || myGen != Volatile.Read(ref _sessionGen)) return;

        var openedChannels = new List<MicChannel>();
        Exception? lastErr = null;
        foreach (var dev in devices)
        {
            bool isMuted = false;
            try { isMuted = dev.AudioEndpointVolume.Mute; } catch { }

            try
            {
                var recorder = new WasapiRecorderBuilder()
                    .WithDevice(dev)
                    .Build();

                var ch = new MicChannel
                {
                    DeviceName = dev.FriendlyName,
                    Capture = recorder,
                    Format = recorder.WaveFormat,
                    IsMuted = isMuted
                };

                recorder.DataAvailable += (buf, flags, _, _) => OnChannelAudioData(ch, buf, flags);
                recorder.RecordingStopped += (_, args) =>
                {
                    // If one secondary external mic disconnects while others remain active, keep listening on the rest
                    if (args.Exception is not null && myGen == Volatile.Read(ref _sessionGen))
                    {
                        bool anyAlive;
                        lock (_sessionLock)
                        {
                            _channels.Remove(ch);
                            if (ReferenceEquals(_activeChannel, ch)) _activeChannel = null;
                            anyAlive = _channels.Count > 0;
                        }
                        if (!anyAlive)
                        {
                            IsListening = false;
                            StatusChanged?.Invoke($"Mic error: {args.Exception.Message}");
                        }
                    }
                };
                recorder.StartRecording();
                openedChannels.Add(ch);
            }
            catch (Exception ex)
            {
                lastErr = ex;
            }
        }

        if (openedChannels.Count == 0)
        {
            throw lastErr ?? new InvalidOperationException("No active microphone available.");
        }

        lock (_sessionLock)
        {
            if (_disposed || myCt.IsCancellationRequested || myGen != Volatile.Read(ref _sessionGen))
            {
                foreach (var ch in openedChannels)
                {
                    try { ch.Capture.StopRecording(); ch.Capture.Dispose(); } catch { }
                }
                return;
            }
            _channels.Clear();
            _channels.AddRange(openedChannels);
            _activeChannel = null;
            IsListening = true;
        }

        ActiveDeviceName = openedChannels.Count > 1
            ? $"{openedChannels.Count} microphones"
            : openedChannels[0].DeviceName;

        bool allMuted = openedChannels.All(c => c.IsMuted);
        _ = Task.Run(() => RunVadLoopAsync(myGen, myCt), myCt);

        StatusChanged?.Invoke(allMuted
            ? $"Mic is muted in Windows ({ActiveDeviceName})"
            : $"Listening ({ActiveDeviceName})");
    }

    public async Task StopAndTranscribeAsync()
    {
        long myGen;
        CancellationToken myCt;
        MicChannel? active;
        lock (_sessionLock)
        {
            myGen = Volatile.Read(ref _sessionGen);
            myCt = _sessionCts?.Token ?? CancellationToken.None;
            active = _activeChannel;
            if (!IsListening && _channels.Count == 0) return;
            IsListening = false;
        }

        StopCaptureCore();

        float[]? remaining = null;
        if (active is not null)
        {
            float[]? tail = null;
            lock (active.IncomingLock)
            {
                if (active.IncomingAudio.Count > 0)
                {
                    tail = active.IncomingAudio.ToArray();
                    active.IncomingAudio.Clear();
                }
            }
            lock (active.BufferLock)
            {
                if (tail is not null) active.PcmBuffer.AddRange(tail);
                if (active.HasSpeech && active.PcmBuffer.Count >= MinChunkSamples)
                {
                    remaining = active.PcmBuffer.ToArray();
                }
                active.PcmBuffer.Clear();
                active.HasSpeech = false;
                active.SilenceMs = 0;
            }
        }

        if (remaining is not null)
        {
            await TranscribeChunkAsync(remaining, myGen, myCt);
        }
        else
        {
            try
            {
                await _transcribeLock.WaitAsync(myCt);
                _transcribeLock.Release();
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (!myCt.IsCancellationRequested && myGen == Volatile.Read(ref _sessionGen))
        {
            StatusChanged?.Invoke("Ready");
        }
    }

    /// <summary>
    /// Immediately stops all microphone captures, cancels any in-flight or queued Whisper inference,
    /// clears audio buffers, and prevents stale chunks from pasting or updating UI.
    /// Keeps the loaded model warm in memory so restarting is instant.
    /// </summary>
    public void CancelAndReset()
    {
        lock (_sessionLock)
        {
            Interlocked.Increment(ref _sessionGen);
            IsListening = false;
            _activeChannel = null;
            var cts = _sessionCts;
            _sessionCts = null;
            try { cts?.Cancel(); } catch { }
        }

        StopCaptureCore();
    }

    private void StopCaptureCore()
    {
        MicChannel[] snapshot;
        lock (_sessionLock)
        {
            snapshot = [.. _channels];
            _channels.Clear();
            _activeChannel = null;
        }

        foreach (var ch in snapshot)
        {
            ch.VoiceActive = false;
            try
            {
                ch.Capture.StopRecording();
                ch.Capture.Dispose();
            }
            catch { }
        }
        MicLevelChanged?.Invoke(0);
    }

    private void EnsureVadLoadedSafe()
    {
        if (!IsVadModelInstalled()) return;
        lock (_vadLock)
        {
            if (_vadProcessor is not null) return;
            try
            {
                _vadFactory = WhisperVadFactory.FromPath(VadModelPath);
                _vadProcessor = _vadFactory.CreateBuilder()
                    .WithThreads(1)
                    .WithUseGpu(false)
                    .WithThreshold(0.32f) // Sensitive to soft human speech while rejecting keyboard/fan (< 0.12)
                    .WithMinSpeechDuration(TimeSpan.FromMilliseconds(64))
                    .WithMinSilenceDuration(TimeSpan.FromMilliseconds(100))
                    .WithSpeechPadding(TimeSpan.Zero)
                    .Build();
            }
            catch
            {
                _vadProcessor?.Dispose();
                _vadProcessor = null;
                _vadFactory?.Dispose();
                _vadFactory = null;
            }
        }
    }

    private static WhisperFactory CreateFactorySafe(string path)
    {
        try
        {
            return WhisperFactory.FromPath(path, new WhisperFactoryOptions
            {
                UseGpu = true,
                UseFlashAttention = false
            });
        }
        catch
        {
            return WhisperFactory.FromPath(path, new WhisperFactoryOptions
            {
                UseGpu = false,
                UseFlashAttention = false
            });
        }
    }

    private static void UpdateLoadedBackendLabel()
    {
        string? lib = RuntimeOptions.LoadedLibrary?.ToString();
        if (string.IsNullOrWhiteSpace(lib))
        {
            LastLoadedBackendLabel = null;
            return;
        }

        bool isGpu = lib.Contains("Vulkan", StringComparison.OrdinalIgnoreCase)
            || lib.Contains("Cuda", StringComparison.OrdinalIgnoreCase)
            || lib.Contains("CoreML", StringComparison.OrdinalIgnoreCase)
            || lib.Contains("OpenVino", StringComparison.OrdinalIgnoreCase);
        LastLoadedBackendLabel = isGpu ? "GPU" : "CPU";
    }

    private void RebuildProcessorLocked(string langCode)
    {
        if (_factory is null) return;
        int physCores = Math.Max(1, Environment.ProcessorCount / 2);
        int threads = Math.Clamp(physCores, Math.Min(4, Environment.ProcessorCount), 8);

        _processor?.Dispose();
        var builder = _factory.CreateBuilder()
            .WithThreads(threads)
            .WithNoContext()
            .WithProbabilities()
            .WithNoSpeechThreshold(0.65f)
            .WithLogProbThreshold(-1.2f)
            .WithMaxTokensPerSegment(MaxTokensPerChunk)
            .WithTemperature(0f)
            .WithTemperatureInc(0f);

        if (langCode == "auto")
        {
            builder.WithLanguageDetection();
        }
        else
        {
            builder.WithLanguage(langCode);
        }

        // Beam search (beam=3) gives far better Indonesian word boundaries & spelling with tiny cost on turbo's 4-layer decoder
        builder.WithBeamSearchSamplingStrategy(b => b.WithBeamSize(3));
        _processor = builder.Build();
        _processorLang = langCode;
    }

    private void OnChannelAudioData(MicChannel ch, ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags)
    {
        if (!IsListening || buffer.IsEmpty) return;

        int channels = Math.Max(1, ch.Format.Channels);
        int srcRate = Math.Max(8000, ch.Format.SampleRate);
        bool isFloat = ch.Format.Encoding == WaveFormatEncoding.IeeeFloat
            || (ch.Format is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
        int bytesPerSample = Math.Max(2, ch.Format.BitsPerSample / 8);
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

        // Only the active human-speaking microphone drives the waveform bars (silent mics never zero it out)
        var active = _activeChannel;
        if (ReferenceEquals(active, ch) && ch.VoiceActive)
        {
            float rms = (float)Math.Sqrt(sumSq / frameCount);
            MicLevelChanged?.Invoke(Math.Clamp(Math.Sqrt(rms * 6.0) * 2.2, 0.14, 1.0));
        }

        // Anti-aliasing 2nd-order Butterworth LPF (7 kHz) before downsampling from 44.1/48kHz -> 16kHz
        // Prevents high-frequency aliasing from corrupting consonants (n, s, d, h) in Whisper's mel spectrogram
        if (srcRate > SampleRate + 500)
        {
            if (!ch.AaInitialized)
            {
                const double fc = 7000.0;
                double k = Math.Tan(Math.PI * fc / srcRate);
                double k2 = k * k;
                double norm = 1.0 / (1.0 + (Math.Sqrt(2.0) * k) + k2);
                ch.AaB0 = k2 * norm;
                ch.AaB1 = 2.0 * ch.AaB0;
                ch.AaB2 = ch.AaB0;
                ch.AaA1 = 2.0 * (k2 - 1.0) * norm;
                ch.AaA2 = (1.0 - (Math.Sqrt(2.0) * k) + k2) * norm;
                ch.AaInitialized = true;
            }

            double b0 = ch.AaB0, b1 = ch.AaB1, b2 = ch.AaB2, a1 = ch.AaA1, a2 = ch.AaA2;
            double z1 = ch.AaZ1, z2 = ch.AaZ2;
            for (int i = 0; i < frameCount; i++)
            {
                double x = mono[i];
                double y = (b0 * x) + z1;
                z1 = (b1 * x) - (a1 * y) + z2;
                z2 = (b2 * x) - (a2 * y);
                mono[i] = (float)y;
            }
            ch.AaZ1 = z1;
            ch.AaZ2 = z2;
        }

        double ratio = srcRate / (double)SampleRate;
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

        lock (ch.IncomingLock)
        {
            ch.IncomingAudio.AddRange(resampled);
        }
        if (_audioSignal.CurrentCount == 0)
        {
            try { _audioSignal.Release(); } catch { }
        }
    }

    private async Task RunVadLoopAsync(long myGen, CancellationToken myCt)
    {
        try
        {
            while (IsListening && !myCt.IsCancellationRequested && myGen == Volatile.Read(ref _sessionGen))
            {
                await _audioSignal.WaitAsync(120, myCt);
                if (!IsListening || myCt.IsCancellationRequested || myGen != Volatile.Read(ref _sessionGen)) break;

                MicChannel[] channels;
                lock (_sessionLock)
                {
                    if (_channels.Count == 0) break;
                    channels = [.. _channels];
                }

                // Drain all channels into their per-channel staging buffers
                foreach (var ch in channels)
                {
                    lock (ch.IncomingLock)
                    {
                        if (ch.IncomingAudio.Count > 0)
                        {
                            ch.Staging.AddRange(ch.IncomingAudio);
                            ch.IncomingAudio.Clear();
                        }
                    }
                }

                // Process synchronized 160ms steps whenever any channel has >= VadStepSamples ready
                while (true)
                {
                    if (!IsListening || myCt.IsCancellationRequested || myGen != Volatile.Read(ref _sessionGen)) break;

                    bool anyStepped = false;
                    foreach (var ch in channels)
                    {
                        if (ch.Staging.Count < VadStepSamples) continue;
                        anyStepped = true;

                        float[] step = new float[VadStepSamples];
                        ch.Staging.CopyTo(0, step, 0, VadStepSamples);
                        ch.Staging.RemoveRange(0, VadStepSamples);

                        // Slide rolling 512ms window for Silero neural VAD
                        if (ch.RingFill < VadWindowSamples)
                        {
                            int toCopy = Math.Min(VadStepSamples, VadWindowSamples - ch.RingFill);
                            Array.Copy(step, 0, ch.VadRing, ch.RingFill, toCopy);
                            ch.RingFill += toCopy;
                            if (toCopy < VadStepSamples)
                            {
                                int rem = VadStepSamples - toCopy;
                                Array.Copy(ch.VadRing, rem, ch.VadRing, 0, VadWindowSamples - rem);
                                Array.Copy(step, toCopy, ch.VadRing, VadWindowSamples - rem, rem);
                            }
                        }
                        else
                        {
                            Array.Copy(ch.VadRing, VadStepSamples, ch.VadRing, 0, VadWindowSamples - VadStepSamples);
                            Array.Copy(step, 0, ch.VadRing, VadWindowSamples - VadStepSamples, VadStepSamples);
                        }

                        bool voiceActive = DetectHumanVoiceWindow(ch, step, out int trailingSilenceMs, out float voiceScore);
                        ch.VoiceActive = voiceActive;
                        ch.VoiceScore = voiceScore;

                        lock (ch.BufferLock)
                        {
                            ch.PcmBuffer.AddRange(step);
                            if (voiceActive)
                            {
                                ch.HasSpeech = true;
                                ch.SilenceMs = 0;
                                ch.UtteranceAgeMs += 160;
                            }
                            else if (ch.HasSpeech)
                            {
                                ch.SilenceMs = Math.Max(ch.SilenceMs + 160, trailingSilenceMs);
                                ch.UtteranceAgeMs += 160;
                            }
                            else
                            {
                                if (ch.PcmBuffer.Count > PreRollSamples)
                                {
                                    ch.PcmBuffer.RemoveRange(0, ch.PcmBuffer.Count - PreRollSamples);
                                }
                                ch.UtteranceAgeMs = 0;
                            }
                        }
                    }

                    if (!anyStepped) break;

                    // Single active-speaker arbitration across all active microphones (prevents double-paste)
                    var current = _activeChannel;
                    if (current is null)
                    {
                        MicChannel? best = null;
                        foreach (var ch in channels)
                        {
                            if (ch.VoiceActive && (best is null || ch.VoiceScore > best.VoiceScore))
                            {
                                best = ch;
                            }
                        }
                        if (best is not null)
                        {
                            _activeChannel = best;
                            ActiveDeviceName = best.DeviceName;
                            current = best;
                        }
                    }
                    else if (current.UtteranceAgeMs <= 480)
                    {
                        // Early handoff if a clearer/closer mic (e.g. Bluetooth headset with slight latency) takes over
                        foreach (var ch in channels)
                        {
                            if (!ReferenceEquals(ch, current) && ch.VoiceActive && ch.VoiceScore > current.VoiceScore * 1.6f)
                            {
                                _activeChannel = ch;
                                ActiveDeviceName = ch.DeviceName;
                                current = ch;
                                break;
                            }
                        }
                    }

                    if (current is null || !current.VoiceActive)
                    {
                        MicLevelChanged?.Invoke(0);
                    }

                    if (current is not null)
                    {
                        float[]? chunkToTranscribe = null;
                        lock (current.BufferLock)
                        {
                            if (current.HasSpeech && current.PcmBuffer.Count >= MinChunkSamples)
                            {
                                bool endOfSpeech = current.SilenceMs >= EndOfSpeechSilenceMs;
                                bool midClausePause = current.PcmBuffer.Count >= MidClauseSamples && current.SilenceMs >= MidClauseSilenceMs;
                                bool maxCapReached = current.PcmBuffer.Count >= MaxChunkSamples;

                                if (endOfSpeech || midClausePause || maxCapReached)
                                {
                                    chunkToTranscribe = current.PcmBuffer.ToArray();
                                }
                            }
                        }

                        if (chunkToTranscribe is not null)
                        {
                            // Reset ALL channels back to pre-roll so secondary mics never echo the same utterance
                            foreach (var ch in channels)
                            {
                                lock (ch.BufferLock)
                                {
                                    ch.PcmBuffer.Clear();
                                    ch.HasSpeech = false;
                                    ch.SilenceMs = 0;
                                    ch.UtteranceAgeMs = 0;
                                }
                            }
                            _activeChannel = null;
                            MicLevelChanged?.Invoke(0);
                            _ = TranscribeChunkAsync(chunkToTranscribe, myGen, myCt);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private static float[]? BuildPreGainedProbe(float[] source, int length, out float rawRms)
    {
        float peak = 0;
        double sumSq = 0;
        for (int i = 0; i < length; i++)
        {
            float s = source[i];
            float a = Math.Abs(s);
            if (a > peak) peak = a;
            sumSq += s * s;
        }

        rawRms = (float)Math.Sqrt(sumSq / Math.Max(1, length));
        if (peak < VadMinPeakFloor) return null;

        float[] probe = new float[length];
        if (peak < VadTargetPeak)
        {
            float gain = Math.Min(VadMaxBoost, VadTargetPeak / peak);
            for (int i = 0; i < length; i++)
            {
                probe[i] = Math.Clamp(source[i] * gain, -1.0f, 1.0f);
            }
        }
        else
        {
            Array.Copy(source, 0, probe, 0, length);
        }
        return probe;
    }

    private bool DetectHumanVoiceWindow(MicChannel ch, float[] latestStep, out int trailingSilenceMs, out float voiceScore)
    {
        int validLen = ch.RingFill;
        if (validLen >= 4096)
        {
            float[]? boosted = BuildPreGainedProbe(ch.VadRing, validLen, out float rawRms);
            if (boosted is null)
            {
                trailingSilenceMs = (int)Math.Round((validLen * 1000.0) / SampleRate);
                voiceScore = 0;
                return false;
            }

            lock (_vadLock)
            {
                if (_vadProcessor is not null)
                {
                    double windowMs = (validLen * 1000.0) / SampleRate;
                    double lastEndMs = -1;
                    foreach (var seg in _vadProcessor.DetectSpeech(boosted))
                    {
                        double endMs = seg.End.TotalMilliseconds;
                        if (endMs > lastEndMs) lastEndMs = endMs;
                    }

                    if (lastEndMs < 0)
                    {
                        trailingSilenceMs = (int)Math.Round(windowMs);
                        voiceScore = 0;
                        return false;
                    }

                    trailingSilenceMs = Math.Max(0, (int)Math.Round(windowMs - lastEndMs));
                    bool active = trailingSilenceMs < 200;
                    voiceScore = active ? Math.Max(0.001f, rawRms) : 0;
                    return active;
                }
            }
        }

        // Offline fallback (speech-band 280Hz..3400Hz filter + ZCR + continuously adapting floor)
        double sumSq = 0;
        int zeroCrossings = 0;
        float prevFiltered = 0;
        for (int i = 0; i < latestStep.Length; i++)
        {
            float x = latestStep[i];
            float hp = 0.895f * (ch.BpHpPrevOut + x - ch.BpHpPrevIn);
            ch.BpHpPrevIn = x;
            ch.BpHpPrevOut = hp;
            float lp = ch.BpLpPrevOut + 0.57f * (hp - ch.BpLpPrevOut);
            ch.BpLpPrevOut = lp;

            sumSq += lp * lp;
            if (i > 0 && ((lp >= 0f && prevFiltered < 0f) || (lp < 0f && prevFiltered >= 0f)))
            {
                zeroCrossings++;
            }
            prevFiltered = lp;
        }

        float rms = (float)Math.Sqrt(sumSq / latestStep.Length);
        float zcr = (float)zeroCrossings / latestStep.Length;

        if (rms < ch.FallbackNoiseFloor)
        {
            ch.FallbackNoiseFloor = (ch.FallbackNoiseFloor * 0.80f) + (rms * 0.20f);
        }
        else
        {
            ch.FallbackNoiseFloor = (ch.FallbackNoiseFloor * 0.985f) + (rms * 0.015f);
        }
        ch.FallbackNoiseFloor = Math.Clamp(ch.FallbackNoiseFloor, 0.0012f, 0.04f);

        float thresh = ch.HasSpeech
            ? Math.Max(FallbackMinKeepRms, ch.FallbackNoiseFloor * 1.55f)
            : Math.Max(FallbackMinStartRms, ch.FallbackNoiseFloor * 2.3f);
        bool speechLikeZcr = zcr is >= 0.015f and <= 0.36f;
        bool activeFallback = rms >= thresh && speechLikeZcr;
        trailingSilenceMs = activeFallback ? 0 : 160;
        voiceScore = activeFallback ? rms : 0;
        return activeFallback;
    }

    private float[]? PrepareSpeechChunk(float[] samples, out int speechMs)
    {
        float[]? boostedForVad = BuildPreGainedProbe(samples, samples.Length, out _);
        if (boostedForVad is null)
        {
            speechMs = 0;
            return null;
        }

        int start = 0;
        int end = samples.Length - 1;
        speechMs = (int)((samples.Length * 1000L) / SampleRate);

        // Verify with pre-gained Silero VAD so quiet voices pass cleanly while non-speech noise is rejected
        lock (_vadLock)
        {
            if (_vadProcessor is not null)
            {
                double firstStartMs = double.MaxValue;
                double lastEndMs = -1;
                double totalSpeechMs = 0;
                foreach (var seg in _vadProcessor.DetectSpeech(boostedForVad))
                {
                    double s = seg.Start.TotalMilliseconds;
                    double e = seg.End.TotalMilliseconds;
                    if (e > s)
                    {
                        totalSpeechMs += (e - s);
                        if (s < firstStartMs) firstStartMs = s;
                        if (e > lastEndMs) lastEndMs = e;
                    }
                }

                if (lastEndMs < 0 || totalSpeechMs < 80)
                {
                    speechMs = 0;
                    return null;
                }

                speechMs = (int)Math.Round(totalSpeechMs);
                const int leadPadSamples = SampleRate * 320 / 1000;
                const int tailPadSamples = SampleRate * 280 / 1000;
                start = Math.Max(0, (int)(firstStartMs * SampleRate / 1000.0) - leadPadSamples);
                end = Math.Min(samples.Length - 1, (int)(lastEndMs * SampleRate / 1000.0) + tailPadSamples);
            }
        }

        int len = end - start + 1;
        if (len < MinChunkSamples / 2) return null;

        float[] cropped = (start == 0 && end == samples.Length - 1)
            ? samples
            : samples[start..(end + 1)];

        float peak = 0;
        for (int i = 0; i < cropped.Length; i++)
        {
            float a = Math.Abs(cropped[i]);
            if (a > peak) peak = a;
        }
        if (peak < VadMinPeakFloor) return null;

        if (peak < 0.75f)
        {
            float gain = Math.Min(14.0f, 0.78f / peak);
            for (int i = 0; i < cropped.Length; i++)
            {
                cropped[i] = Math.Clamp(cropped[i] * gain, -1.0f, 1.0f);
            }
        }

        return cropped;
    }

    private static bool IsHallucination(string text, float avgProb, int speechMs)
    {
        string normalized = text.Trim().TrimEnd('.', '!', '?', ',', '…');
        if (string.IsNullOrWhiteSpace(normalized)) return true;
        if (AlwaysBlockedHallucinations.Contains(normalized)) return true;

        foreach (string banned in AlwaysBlockedHallucinations)
        {
            if (banned.Length >= 10 && normalized.Contains(banned, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (LowConfidenceHallucinations.Contains(normalized) && (avgProb < 0.68f || speechMs < 350))
        {
            return true;
        }

        return false;
    }

    private async Task TranscribeChunkAsync(float[] samples, long sessionGen, CancellationToken ct)
    {
        if (_disposed || ct.IsCancellationRequested || sessionGen != Volatile.Read(ref _sessionGen)) return;

        bool lockAcquired = false;
        try
        {
            await _transcribeLock.WaitAsync(ct);
            lockAcquired = true;

            if (_disposed || _factory is null || ct.IsCancellationRequested || sessionGen != Volatile.Read(ref _sessionGen))
            {
                return;
            }

            string desiredLang = _requestedLang;
            if (_processor is null || _processorLang != desiredLang)
            {
                RebuildProcessorLocked(desiredLang);
            }
            if (_processor is null) return;

            float[]? prepared = PrepareSpeechChunk(samples, out int speechMs);
            if (prepared is null)
            {
                if (IsListening) StatusChanged?.Invoke($"Listening ({ActiveDeviceName})");
                return;
            }

            StatusChanged?.Invoke("Transcribing…");
            var sw = Stopwatch.StartNew();
            var sb = new StringBuilder();
            float probSum = 0;
            int probCount = 0;

            await foreach (var seg in _processor.ProcessAsync(prepared, ct))
            {
                if (ct.IsCancellationRequested || sessionGen != Volatile.Read(ref _sessionGen)) return;
                string chunk = seg.Text.Trim();
                if (string.IsNullOrEmpty(chunk) || chunk.StartsWith('[') || chunk.StartsWith('(')) continue;
                if (seg.Probability > 0f && seg.Probability < 0.20f) continue;

                if (sb.Length > 0) sb.Append(' ');
                sb.Append(chunk);
                if (seg.Probability > 0f)
                {
                    probSum += seg.Probability;
                    probCount++;
                }
            }
            sw.Stop();
            LastTranscribeMs = sw.ElapsedMilliseconds;

            if (ct.IsCancellationRequested || sessionGen != Volatile.Read(ref _sessionGen)) return;

            string final = sb.ToString().Trim();
            float avgProb = probCount > 0 ? (probSum / probCount) : 1.0f;

            if (!string.IsNullOrEmpty(final) && !IsHallucination(final, avgProb, speechMs))
            {
                TranscribedText?.Invoke(final);
            }
            else if (IsListening)
            {
                StatusChanged?.Invoke($"Listening ({ActiveDeviceName})");
            }
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            if (lockAcquired)
            {
                _transcribeLock.Release();
            }
        }
    }

    private void OnModelRemoved(string removedPath)
    {
        if (!string.Equals(_loadedModelPath, removedPath, StringComparison.OrdinalIgnoreCase)) return;
        CancelAndReset();
        if (_transcribeLock.Wait(1500))
        {
            try
            {
                _processor?.Dispose();
                _processor = null;
                _processorLang = null;
                _factory?.Dispose();
                _factory = null;
                _loadedModelPath = null;
                LastLoadedBackendLabel = null;
            }
            finally
            {
                _transcribeLock.Release();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ModelRemoved -= OnModelRemoved;
        CancelAndReset();
        if (_transcribeLock.Wait(500))
        {
            try
            {
                _processor?.Dispose();
                _factory?.Dispose();
            }
            finally
            {
                _transcribeLock.Release();
            }
        }
        lock (_vadLock)
        {
            _vadProcessor?.Dispose();
            _vadProcessor = null;
            _vadFactory?.Dispose();
            _vadFactory = null;
        }
        _audioSignal.Dispose();
        _transcribeLock.Dispose();
    }
}
