using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Winch.Core.Settings;
using Winch.Core.Win32;
using Winch.Features.Clipboard;
using Winch.Features.Voice;
using Winch.UI.Theme;

namespace Winch.UI.Modals;

/// <summary>
/// Dynamic Island style Floating Glass Pill for Offline Whisper Voice-to-Text.
/// Layout: [ &lt; ] | [ ID v ] | [ 4-bar wave / status ] | [ Start / Stop / Download ] | [ x ]
/// </summary>
public sealed class VoiceModalWindow : GlassModalWindow
{
    private readonly ClipboardHistoryService _clipboardService;
    private readonly WhisperVoiceService _whisper = new();
    private readonly Border _shell = new();
    private readonly Grid _bar = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly List<FrameworkElement> _toolbarButtons = [];
    private readonly Dictionary<string, FrameworkElement> _controls = new();
    private Border? _langChip;
    private string? _pendingFocusKey;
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
        EnableUserResize(ModalResizeAxes.Horizontal, minWidth: 260, minHeight: 48, maxWidth: 640);

        Closed += (_, _) =>
        {
            _downloadCts?.Cancel();
            _whisper.Dispose();
        };

        PreviewKeyDown += OnPreviewKeyDown;
        Rebuild();
    }

    protected override void OnEscapeClose()
    {
        if (_whisper.IsListening) _ = _whisper.StopAndTranscribeAsync();
        HandleCloseClick();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;

        if (e.Key == Key.Left)
        {
            if (KeyboardNavHelper.MoveFocusInList(_toolbarButtons, -1, wrap: true)) e.Handled = true;
            return;
        }
        if (e.Key == Key.Right)
        {
            if (KeyboardNavHelper.MoveFocusInList(_toolbarButtons, 1, wrap: true)) e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        if (e.Key == Key.L && _langChip is not null)
        {
            KeyboardNavHelper.FocusByKeyboard(_langChip);
            if (_langChip.Tag is Action openDropdown) openDropdown();
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space && !_toolbarButtons.Any(b => b.IsKeyboardFocusWithin))
        {
            if (!WhisperVoiceService.IsModelInstalled())
            {
                if (!_isDownloading) _ = DownloadModelAsync();
            }
            else if (!_isTranscribing)
            {
                _ = ToggleListenAsync();
            }
            e.Handled = true;
        }
    }

    public void CaptureTargetWindow(IntPtr hwnd) => _targetHwnd = hwnd;

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        Rebuild();
    }

    protected override void OnUserResized()
    {
        if (_statusTb is not null) _statusTb.MaxWidth = double.PositiveInfinity;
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
        _bar.ColumnDefinitions.Clear();
        _toolbarButtons.Clear();
        _controls.Clear();
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        void RegisterControl(string key, FrameworkElement el)
        {
            _toolbarButtons.Add(el);
            _controls[key] = el;
        }

        var leftCluster = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        // Back
        var backBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.ChevronLeft, "Back", false, HandleBackClick, isLight, 15);
        RegisterControl("back", backBtn);
        leftCluster.Children.Add(backBtn);
        leftCluster.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Fixed-width Language dropdown chip (never shifts pill width)
        string langCode = string.Equals(lang, "English", StringComparison.OrdinalIgnoreCase) ? "EN" : "ID";
        var langChip = ModalChromeBuilder.CreatePillDropdownChip(
            displayText: langCode,
            fixedWidth: 54,
            options: [("Indonesia", "Indonesian"), ("English", "English")],
            activeValue: langCode == "EN" ? "English" : "Indonesia",
            onPicked: picked =>
            {
                SettingsService.Current.VoiceToText.Language = picked;
                SettingsService.Save();
                if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = "lang";
                Rebuild();
            },
            isLight: isLight,
            tooltip: "Language");
        _langChip = langChip;
        RegisterControl("lang", langChip);
        leftCluster.Children.Add(langChip);
        Grid.SetColumn(leftCluster, 0);
        _bar.Children.Add(leftCluster);

        // Center live waveform + compact status text (stretches smoothly when user widens pill)
        var centerPanel = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0)
        };
        centerPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        centerPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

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
            Grid.SetColumn(wavePanel, 0);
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
            MinWidth = 44,
            MaxWidth = HasUserResized ? double.PositiveInfinity : 126,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(_statusTb, 1);
        centerPanel.Children.Add(_statusTb);
        Grid.SetColumn(centerPanel, 1);
        _bar.Children.Add(centerPanel);

        var rightCluster = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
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
            RegisterControl("action", dlBtn);
            rightCluster.Children.Add(dlBtn);
        }
        else
        {
            string btnLabel = _isTranscribing ? "…" : (_whisper.IsListening ? "Stop" : "Start");
            var listenBtn = ModalChromeBuilder.CreatePillButton(btnLabel, true, () =>
            {
                if (!_isTranscribing) _ = ToggleListenAsync();
            }, isLight);
            listenBtn.CornerRadius = new CornerRadius(15);
            listenBtn.Width = 60;
            listenBtn.Height = 30;
            listenBtn.Padding = new Thickness(0);
            RegisterControl("action", listenBtn);
            rightCluster.Children.Add(listenBtn);
        }

        rightCluster.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Close
        var closeBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.CloseX, "Close", false, () =>
            {
                if (_whisper.IsListening) _ = _whisper.StopAndTranscribeAsync();
                HandleCloseClick();
            }, isLight, 14);
        RegisterControl("close", closeBtn);
        rightCluster.Children.Add(closeBtn);
        Grid.SetColumn(rightCluster, 2);
        _bar.Children.Add(rightCluster);

        if (_pendingFocusKey is string key)
        {
            _pendingFocusKey = null;
            if (KeyboardNavHelper.IsKeyboardMode && _controls.TryGetValue(key, out var target))
            {
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => KeyboardNavHelper.FocusByKeyboard(target));
            }
        }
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
