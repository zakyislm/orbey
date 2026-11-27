using System.Windows;
using System.Windows.Controls;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;
using WindowsAssistiveTouch.Features.Clipboard;
using WindowsAssistiveTouch.Features.Voice;

namespace WindowsAssistiveTouch.UI.Modals;

public sealed class VoiceModalWindow : GlassModalWindow
{
    private static readonly string[] Languages = ["Indonesia", "English"];

    private readonly ClipboardHistoryService _clipboardService;
    private readonly WhisperVoiceService _whisper = new();
    private readonly Border _shell = new();
    private readonly StackPanel _stack = new();
    private TextBlock? _transcriptTb;
    private Border[]? _waveBars;
    private int _wavePhase;

    private bool _isDownloading;
    private bool _isTranscribing;
    private string _statusText = "Ready (Whisper offline)";
    private IntPtr _targetHwnd;
    private CancellationTokenSource? _downloadCts;

    public VoiceModalWindow(
        SettingsService settingsService,
        ClipboardHistoryService clipboardService,
        Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: true)
    {
        _clipboardService = clipboardService;

        _whisper.StatusChanged += status =>
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                _statusText = status;
                if (_transcriptTb is not null) _transcriptTb.Text = status;
            });
        };

        _whisper.MicLevelChanged += level =>
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_waveBars is null) return;
                _wavePhase++;
                double[] weights = [0.65, 1.0, 0.92, 0.72];
                for (int i = 0; i < _waveBars.Length; i++)
                {
                    double ripple = 0.85 + 0.15 * Math.Sin((_wavePhase * 0.7) + (i * 1.4));
                    double h = 7 + (level * 19.0 * weights[i] * ripple);
                    _waveBars[i].Height = Math.Clamp(h, 7, 26);
                }
            });
        };

        _whisper.TranscribedText += text =>
        {
            _ = Dispatcher.BeginInvoke(async () =>
            {
                _statusText = text;
                if (_transcriptTb is not null) _transcriptTb.Text = text;

                // Prefer whichever external window is currently focused (e.g. Notepad clicked after opening Voice)
                IntPtr dest = _targetHwnd;
                var fg = NativeMethods.GetForegroundWindow();
                if (fg != IntPtr.Zero)
                {
                    NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
                    if (pid != (uint)Environment.ProcessId) dest = fg;
                }

                await _clipboardService.PasteTextAsync(text + " ", dest);
            });
        };

        Width = 350;
        SizeToContent = SizeToContent.Height;

        _shell.CornerRadius = new CornerRadius(16);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(16);
        _shell.Child = _stack;
        Content = WrapWithGlassBackdrop(_shell);

        Closed += (_, _) =>
        {
            _downloadCts?.Cancel();
            _whisper.Dispose();
        };

        Rebuild();
    }

    public void CaptureTargetWindow(IntPtr hwnd) => _targetHwnd = hwnd;

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        Rebuild();
    }

    private void Rebuild()
    {
        bool isLight = EffectiveIsLight;
        string lang = SettingsService.Current.VoiceToText.Language;
        bool installed = WhisperVoiceService.IsModelInstalled();

        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);

        _stack.Children.Clear();
        _stack.Children.Add(ModalChromeBuilder.BuildHeader("Voice", HandleBackClick, () =>
        {
            if (_whisper.IsListening) _ = _whisper.StopAndTranscribeAsync();
            HandleCloseClick();
        }, BeginWindowDrag, isLight));

        var seg = ModalChromeBuilder.CreateSegmentedControl(Languages, lang, picked =>
        {
            SettingsService.Current.VoiceToText.Language = picked;
            SettingsService.Save();
            Rebuild();
        }, isLight);
        seg.HorizontalAlignment = HorizontalAlignment.Left;
        seg.Margin = new Thickness(0, 0, 0, 10);
        _stack.Children.Add(seg);

        var previewCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var cardStack = new StackPanel();
        _transcriptTb = new TextBlock
        {
            Text = _isDownloading || installed
                ? _statusText
                : "Download offline Whisper model (~75 MB) for Indonesia & English.",
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        cardStack.Children.Add(_transcriptTb);

        if (_whisper.IsListening)
        {
            var wavePanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Height = 28,
                Margin = new Thickness(0, 10, 0, 2)
            };
            _waveBars = new Border[4];
            var barFill = ModalChromeBuilder.AccentFill(isLight);
            for (int i = 0; i < 4; i++)
            {
                var bar = new Border
                {
                    Width = 7,
                    Height = 7,
                    CornerRadius = new CornerRadius(3.5),
                    Background = barFill,
                    Margin = new Thickness(3.5, 0, 3.5, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                _waveBars[i] = bar;
                wavePanel.Children.Add(bar);
            }
            cardStack.Children.Add(wavePanel);
        }
        else
        {
            _waveBars = null;
        }

        previewCard.Child = cardStack;
        _stack.Children.Add(previewCard);

        var controls = new Grid();
        if (!installed)
        {
            var dlBtn = ModalChromeBuilder.CreatePillButton(_isDownloading ? "Downloading…" : "Download Model", true, () =>
            {
                if (!_isDownloading) _ = DownloadModelAsync();
            }, isLight);
            dlBtn.HorizontalAlignment = HorizontalAlignment.Right;
            controls.Children.Add(dlBtn);
        }
        else
        {
            string btnLabel = _isTranscribing ? "Transcribing…" : (_whisper.IsListening ? "Stop" : "Start");
            var listenBtn = ModalChromeBuilder.CreatePillButton(btnLabel, true, () =>
            {
                if (!_isTranscribing) _ = ToggleListenAsync();
            }, isLight);
            listenBtn.HorizontalAlignment = HorizontalAlignment.Right;
            controls.Children.Add(listenBtn);
        }

        _stack.Children.Add(controls);
    }

    private async Task DownloadModelAsync()
    {
        _isDownloading = true;
        _downloadCts = new CancellationTokenSource();
        _statusText = "Downloading Whisper model… 0%";
        Rebuild();

        try
        {
            var progress = new Progress<double>(p =>
            {
                _statusText = $"Downloading Whisper model… {(int)Math.Round(p * 100)}%";
                if (_transcriptTb is not null) _transcriptTb.Text = _statusText;
            });
            await WhisperVoiceService.DownloadModelAsync(progress, _downloadCts.Token);
            _statusText = "Whisper ready. Press Start to speak.";
        }
        catch (Exception ex)
        {
            _statusText = $"Download failed: {ex.Message}";
        }
        finally
        {
            _isDownloading = false;
            Rebuild();
        }
    }

    private async Task ToggleListenAsync()
    {
        if (!_whisper.IsListening)
        {
            try
            {
                _whisper.Start(SettingsService.Current.VoiceToText.Language, SettingsService.Current.VoiceToText.MicrophoneDevice);
                _statusText = $"Listening ({_whisper.ActiveDeviceName})";
            }
            catch (Exception ex)
            {
                _statusText = $"Mic / Whisper error: {ex.Message}";
            }
            Rebuild();
        }
        else
        {
            _isTranscribing = true;
            Rebuild();
            try
            {
                await _whisper.StopAndTranscribeAsync();
            }
            finally
            {
                _isTranscribing = false;
                Rebuild();
            }
        }
    }
}
