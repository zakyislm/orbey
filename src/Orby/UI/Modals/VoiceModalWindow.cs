using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Orby.Core.Settings;
using Orby.Core.Win32;
using Orby.Features.Clipboard;
using Orby.Features.Voice;
using Orby.UI.Theme;

namespace Orby.UI.Modals;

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
    private UIElement? _wavePanel;
    private UIElement? _liveSpinner;
    private Border[]? _waveBars;
    private int _wavePhase;

    private bool _isDownloading;
    private bool _isLoadingModel;
    private bool _isTranscribing;
    private bool _isChunkTranscribing;
    private long _uiSessionSeq;
    private string _statusText = "Ready";
    private IntPtr _targetHwnd;
    private CancellationTokenSource? _downloadCts;

    private string CurrentModelQuality => SettingsService.Current.VoiceToText.ModelQuality;

    public VoiceModalWindow(
        SettingsService settingsService,
        ClipboardHistoryService clipboardService,
        Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: true, cornerRadius: 24)
    {
        _clipboardService = clipboardService;

        _whisper.StatusChanged += status =>
        {
            long evGen = _whisper.CurrentSessionGen;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (!IsVisible || Equals(Tag, "closing") || evGen != _whisper.CurrentSessionGen) return;
                _statusText = ShortenStatus(status);
                _isChunkTranscribing = status.StartsWith("Transcribing", StringComparison.OrdinalIgnoreCase);
                if (_statusTb is not null) _statusTb.Text = _statusText;
                UpdateCenterIndicators();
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
            long evGen = _whisper.CurrentSessionGen;
            _ = Dispatcher.BeginInvoke(async () =>
            {
                if (!IsVisible || Equals(Tag, "closing") || evGen != _whisper.CurrentSessionGen) return;
                _isChunkTranscribing = false;
                _statusText = text.Length > 26 ? text[..26] + "…" : text;
                if (_statusTb is not null) _statusTb.Text = _statusText;
                UpdateCenterIndicators();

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

        Width = 384;
        Height = 48;
        SizeToContent = SizeToContent.Manual;

        _shell.CornerRadius = new CornerRadius(24);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(8, 0, 8, 0);
        _shell.Cursor = Cursors.SizeAll;
        _shell.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);
        _shell.Child = _bar;
        Content = WrapWithGlassBackdrop(_shell);
        EnableUserResize(ModalResizeAxes.Horizontal, minWidth: 340, minHeight: 48, maxWidth: 640);

        ClosingStarted += OnModalClosing;

        Closed += (_, _) =>
        {
            _downloadCts?.Cancel();
            _whisper.Dispose();
        };

        PreviewKeyDown += OnPreviewKeyDown;
        Rebuild();
    }

    private void OnModalClosing()
    {
        if (!_isDownloading)
        {
            AbortSessionAndReset(rebuildUi: true);
        }
    }

    private void AbortSessionAndReset(bool rebuildUi)
    {
        ++_uiSessionSeq;
        _whisper.CancelAndReset();
        _isLoadingModel = false;
        _isTranscribing = false;
        _isChunkTranscribing = false;
        if (!_isDownloading)
        {
            _statusText = "Ready";
        }
        if (rebuildUi) Rebuild();
    }

    private void UpdateCenterIndicators()
    {
        bool showSpinner = _isLoadingModel || _isTranscribing || _isChunkTranscribing;
        if (_liveSpinner is not null)
        {
            _liveSpinner.Visibility = showSpinner ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_wavePanel is not null)
        {
            _wavePanel.Visibility = (!showSpinner && _whisper.IsListening) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    protected override void OnEscapeClose()
    {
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
            if (!WhisperVoiceService.IsModelInstalled(CurrentModelQuality))
            {
                if (!_isDownloading) _ = DownloadModelAsync();
            }
            else if (!_isTranscribing && !_isLoadingModel)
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
        var modelInfo = WhisperVoiceService.GetModelInfo(CurrentModelQuality);
        bool installed = WhisperVoiceService.IsModelInstalled(CurrentModelQuality);
        if (installed && !_isDownloading && _statusText.StartsWith("Model ", StringComparison.Ordinal))
        {
            _statusText = "Ready";
        }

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
        string activeLangVal = lang switch
        {
            var l when string.Equals(l, "Indonesia", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(l, "Indonesian", StringComparison.OrdinalIgnoreCase) => "Indonesia",
            var l when string.Equals(l, "English", StringComparison.OrdinalIgnoreCase) => "English",
            _ => "Auto"
        };
        string langCode = activeLangVal switch
        {
            "Indonesia" => "ID",
            "English" => "EN",
            _ => "Auto"
        };
        var langChip = ModalChromeBuilder.CreatePillDropdownChip(
            displayText: langCode,
            fixedWidth: 68,
            options: [("Auto", "Auto"), ("Indonesia", "Indonesian"), ("English", "English")],
            activeValue: activeLangVal,
            onPicked: picked =>
            {
                SettingsService.Current.VoiceToText.Language = picked;
                SettingsService.Save();
                _whisper.UpdateLanguage(picked);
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

        _wavePanel = null;
        _liveSpinner = null;
        _waveBars = null;

        if (_whisper.IsListening || _isLoadingModel || _isTranscribing)
        {
            var indicatorSlot = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center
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
                _wavePanel = wavePanel;
                indicatorSlot.Children.Add(wavePanel);
            }

            var spinner = ModalChromeBuilder.CreateSpinner(14, ModalChromeBuilder.TextPrimary(isLight), 1.9);
            spinner.Margin = new Thickness(0, 0, 7, 0);
            _liveSpinner = spinner;
            indicatorSlot.Children.Add(spinner);

            Grid.SetColumn(indicatorSlot, 0);
            centerPanel.Children.Add(indicatorSlot);
            UpdateCenterIndicators();
        }

        _statusTb = new TextBlock
        {
            Text = _isDownloading || installed ? _statusText : $"Model {modelInfo.EstimatedSizeLabel}",
            Foreground = ModalChromeBuilder.TextSecondary(isLight),
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(_statusTb, 1);
        centerPanel.Children.Add(_statusTb);
        Grid.SetColumn(centerPanel, 1);
        _bar.Children.Add(centerPanel);

        var rightCluster = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        // Action CTA (Download / Downloading [hover -> Cancel] / Start / Stop)
        if (!installed)
        {
            Border dlBtn;
            if (_isDownloading)
            {
                dlBtn = ModalChromeBuilder.CreateDownloadingCancelPill(
                    isLight,
                    onCancel: () => _downloadCts?.Cancel(),
                    out _,
                    height: 30,
                    idleLabel: "Downloading",
                    fixedWidth: 114);
            }
            else
            {
                dlBtn = ModalChromeBuilder.CreatePillButton("Download", isPrimary: true, () => _ = DownloadModelAsync(), isLight);
                dlBtn.CornerRadius = new CornerRadius(15);
                dlBtn.Width = 114;
                dlBtn.Height = 30;
                dlBtn.Padding = new Thickness(0);
            }
            RegisterControl("action", dlBtn);
            rightCluster.Children.Add(dlBtn);
        }
        else
        {
            bool isBusy = _isTranscribing || _isLoadingModel;
            string btnLabel = isBusy ? "Cancel" : (_whisper.IsListening ? "Stop" : "Start");
            var listenBtn = ModalChromeBuilder.CreatePillButton(btnLabel, isPrimary: !isBusy, () =>
            {
                if (isBusy)
                {
                    AbortSessionAndReset(rebuildUi: true);
                }
                else
                {
                    _ = ToggleListenAsync();
                }
            }, isLight);
            listenBtn.CornerRadius = new CornerRadius(15);
            listenBtn.Width = 64;
            listenBtn.Height = 30;
            listenBtn.Padding = new Thickness(0);
            RegisterControl("action", listenBtn);
            rightCluster.Children.Add(listenBtn);
        }

        rightCluster.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Close
        var closeBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.CloseX, "Close", false, HandleCloseClick, isLight, 14);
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
        string quality = CurrentModelQuality;
        var modelInfo = WhisperVoiceService.GetModelInfo(quality);
        _isDownloading = true;
        _downloadCts = new CancellationTokenSource();
        _statusText = "0%";
        Rebuild();

        try
        {
            var progress = new Progress<double>(p =>
            {
                _statusText = $"{(int)Math.Round(p * 100)}%";
                if (_statusTb is not null) _statusTb.Text = _statusText;
            });
            await WhisperVoiceService.DownloadModelAsync(quality, progress, _downloadCts.Token);
            _statusText = "Ready";
        }
        catch (OperationCanceledException)
        {
            _statusText = $"Model {modelInfo.EstimatedSizeLabel}";
        }
        catch (Exception ex)
        {
            _statusText = $"Failed: {ex.Message}";
        }
        finally
        {
            _isDownloading = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
            Rebuild();
        }
    }

    private async Task ToggleListenAsync()
    {
        long mySeq = ++_uiSessionSeq;
        string quality = CurrentModelQuality;
        if (!_whisper.IsListening)
        {
            _isLoadingModel = true;
            _isChunkTranscribing = false;
            _statusText = _whisper.IsModelLoaded(quality) ? "Starting…" : "Loading model…";
            Rebuild();
            try
            {
                await _whisper.StartAsync(
                    SettingsService.Current.VoiceToText.Language,
                    quality,
                    SettingsService.Current.VoiceToText.MicrophoneDevice);
                if (mySeq != _uiSessionSeq) return;
                _statusText = "Listening…";
            }
            catch (Exception ex)
            {
                if (mySeq != _uiSessionSeq) return;
                _statusText = $"Mic error: {ex.Message}";
            }
            finally
            {
                if (mySeq == _uiSessionSeq)
                {
                    _isLoadingModel = false;
                    Rebuild();
                }
            }
        }
        else
        {
            _isTranscribing = true;
            _isChunkTranscribing = false;
            _statusText = "Transcribing…";
            Rebuild();
            try
            {
                await _whisper.StopAndTranscribeAsync();
            }
            finally
            {
                if (mySeq == _uiSessionSeq)
                {
                    _isTranscribing = false;
                    Rebuild();
                }
            }
        }
    }
}
