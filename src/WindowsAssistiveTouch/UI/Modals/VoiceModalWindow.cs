using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;
using WindowsAssistiveTouch.Features.Clipboard;
using WindowsAssistiveTouch.Features.Voice;
using WindowsAssistiveTouch.UI.Theme;

namespace WindowsAssistiveTouch.UI.Modals;

/// <summary>
/// Dynamic Island style Floating Glass Pill for Offline Whisper Voice-to-Text.
/// Layout: [ &lt; ] | [ ID v ] | [ 4-bar wave / status ] | [ Start / Stop / Download ] | [ x ]
/// </summary>
public sealed class VoiceModalWindow : GlassModalWindow
{
    private readonly ClipboardHistoryService _clipboardService;
    private readonly WhisperVoiceService _whisper = new();
    private readonly Border _shell = new();
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock? _statusTb;
    private Border[]? _waveBars;
    private int _wavePhase;

    private bool _isDownloading;
    private bool _isTranscribing;
    private string _statusText = "Ready";
    private IntPtr _targetHwnd;
    private CancellationTokenSource? _downloadCts;

    public VoiceModalWindow(
        SettingsService settingsService,
        ClipboardHistoryService clipboardService,
        Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: true, cornerRadius: 24)
    {
        _clipboardService = clipboardService;

        _whisper.StatusChanged += status =>
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                _statusText = ShortenStatus(status);
                if (_statusTb is not null) _statusTb.Text = _statusText;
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
                    double h = 6 + (level * 18.0 * weights[i] * ripple);
                    _waveBars[i].Height = Math.Clamp(h, 6, 24);
                }
            });
        };

        _whisper.TranscribedText += text =>
        {
            _ = Dispatcher.BeginInvoke(async () =>
            {
                _statusText = text.Length > 26 ? text[..26] + "…" : text;
                if (_statusTb is not null) _statusTb.Text = _statusText;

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

        Height = 48;
        SizeToContent = SizeToContent.Width;

        _shell.CornerRadius = new CornerRadius(24);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(8, 0, 8, 0);
        _shell.Cursor = Cursors.SizeAll;
        _shell.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);
        _shell.Child = _bar;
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

    private static string ShortenStatus(string raw)
    {
        if (raw.StartsWith("Listening", StringComparison.OrdinalIgnoreCase)) return "Listening…";
        return raw.Length > 28 ? raw[..28] + "…" : raw;
    }

    private void Rebuild()
    {
        bool isLight = EffectiveIsLight;
        string lang = SettingsService.Current.VoiceToText.Language;
        bool installed = WhisperVoiceService.IsModelInstalled();

        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);

        _bar.Children.Clear();

        // Back
        _bar.Children.Add(ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.ChevronLeft, "Back", false, HandleBackClick, isLight, 15));
        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Language selector chip (ID v / EN v)
        string langCode = string.Equals(lang, "English", StringComparison.OrdinalIgnoreCase) ? "EN" : "ID";
        var langChip = ModalChromeBuilder.CreatePillSelectorChip(langCode, () =>
        {
            SettingsService.Current.VoiceToText.Language = langCode == "ID" ? "English" : "Indonesia";
            SettingsService.Save();
            Rebuild();
        }, isLight, "Dictation Language (Indonesia / English)");
        _bar.Children.Add(langChip);

        // Center live waveform + compact status text
        var centerPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0)
        };

        if (_whisper.IsListening)
        {
            var wavePanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Height = 26,
                Margin = new Thickness(0, 0, 8, 0)
            };
            _waveBars = new Border[4];
            var barFill = new SolidColorBrush(Color.FromRgb(0x58, 0xAD, 0xFF));
            for (int i = 0; i < 4; i++)
            {
                var bar = new Border
                {
                    Width = 5,
                    Height = 6,
                    CornerRadius = new CornerRadius(2.5),
                    Background = barFill,
                    Margin = new Thickness(2, 0, 2, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                _waveBars[i] = bar;
                wavePanel.Children.Add(bar);
            }
            centerPanel.Children.Add(wavePanel);
        }
        else
        {
            _waveBars = null;
        }

        _statusTb = new TextBlock
        {
            Text = _isDownloading || installed ? _statusText : "Model ~75 MB",
            Foreground = ModalChromeBuilder.TextSecondary(isLight),
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 126,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        centerPanel.Children.Add(_statusTb);
        _bar.Children.Add(centerPanel);

        // Action CTA (Download / Start / Stop)
        if (!installed)
        {
            var dlBtn = ModalChromeBuilder.CreatePillButton(_isDownloading ? "Downloading…" : "Download", true, () =>
            {
                if (!_isDownloading) _ = DownloadModelAsync();
            }, isLight);
            dlBtn.CornerRadius = new CornerRadius(15);
            dlBtn.Height = 30;
            dlBtn.Padding = new Thickness(12, 0, 12, 0);
            _bar.Children.Add(dlBtn);
        }
        else
        {
            string btnLabel = _isTranscribing ? "…" : (_whisper.IsListening ? "Stop" : "Start");
            var listenBtn = ModalChromeBuilder.CreatePillButton(btnLabel, true, () =>
            {
                if (!_isTranscribing) _ = ToggleListenAsync();
            }, isLight);
            listenBtn.CornerRadius = new CornerRadius(15);
            listenBtn.Height = 30;
            listenBtn.Padding = new Thickness(14, 0, 14, 0);
            _bar.Children.Add(listenBtn);
        }

        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Close
        _bar.Children.Add(ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.CloseX, "Close", false, () =>
            {
                if (_whisper.IsListening) _ = _whisper.StopAndTranscribeAsync();
                HandleCloseClick();
            }, isLight, 14));
    }

    private async Task DownloadModelAsync()
    {
        _isDownloading = true;
        _downloadCts = new CancellationTokenSource();
        _statusText = "Downloading 0%";
        Rebuild();

        try
        {
            var progress = new Progress<double>(p =>
            {
                _statusText = $"Downloading {(int)Math.Round(p * 100)}%";
                if (_statusTb is not null) _statusTb.Text = _statusText;
            });
            await WhisperVoiceService.DownloadModelAsync(progress, _downloadCts.Token);
            _statusText = "Ready";
        }
        catch (Exception ex)
        {
            _statusText = $"Failed: {ex.Message}";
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
                _statusText = "Listening…";
            }
            catch (Exception ex)
            {
                _statusText = $"Mic error: {ex.Message}";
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
