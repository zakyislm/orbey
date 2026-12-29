using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Orby.Core.Settings;
using Orby.Features.ScreenRecord;
using Orby.UI.Overlays;
using Orby.UI.Theme;

namespace Orby.UI.Modals;

/// <summary>
/// Compact Floating Glass Pill for Screen Recording.
/// Layout: [ &lt; ] | [ Mic ] [ Audio ] [ Quality v ] | [ ● Record / Stop ] | [ x ]
/// </summary>
public sealed class ScreenRecordModalWindow : GlassModalWindow
{
    private static readonly (string Value, string Label)[] QualityOptions =
    [
        ("Low", "Low · 18 fps"),
        ("Medium", "Medium · 30 fps"),
        ("High", "High · 60 fps")
    ];

    private readonly ScreenRecorderService _recorder = new();
    private readonly Action<bool> _onRecordingStateChanged;
    private readonly DispatcherTimer _timer;
    private readonly Border _shell = new();
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<FrameworkElement> _toolbarButtons = [];
    private readonly Dictionary<string, FrameworkElement> _controls = new();
    private Border? _qualityChip;
    private string? _pendingFocusKey;
    private TextBlock? _recLabelTb;
    private RecordingControlPillWindow? _stopPill;
    private bool _isStopping;

    public ScreenRecordModalWindow(
        SettingsService settingsService,
        Action onBackToPopup,
        Action<bool> onRecordingStateChanged)
        : base(settingsService, onBackToPopup, noActivate: false, cornerRadius: 24)
    {
        _onRecordingStateChanged = onRecordingStateChanged;
        Height = 48;
        SizeToContent = SizeToContent.Width;

        _shell.CornerRadius = new CornerRadius(24);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(8, 0, 8, 0);
        _shell.Cursor = Cursors.SizeAll;
        _shell.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);
        _shell.Child = _bar;
        Content = WrapWithGlassBackdrop(_shell);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) =>
        {
            if (_recorder.IsRecording)
            {
                var el = _recorder.Elapsed;
                if (_recLabelTb is not null) _recLabelTb.Text = $"{(int)el.TotalMinutes:00}:{el.Seconds:00}";
                _stopPill?.UpdateElapsed(el);
            }
        };

        Closed += (_, _) =>
        {
            _timer.Stop();
            _stopPill?.Close();
            _stopPill = null;
            _onRecordingStateChanged(false);
            _recorder.Dispose();
        };

        PreviewKeyDown += OnPreviewKeyDown;
        Rebuild();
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

        if (e.Key == Key.M)
        {
            ToggleMicrophone();
            e.Handled = true;
        }
        else if (e.Key == Key.A)
        {
            ToggleSystemAudio();
            e.Handled = true;
        }
        else if (e.Key == Key.Q && _qualityChip is not null)
        {
            KeyboardNavHelper.FocusByKeyboard(_qualityChip);
            if (_qualityChip.Tag is Action openDropdown) openDropdown();
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space && !_toolbarButtons.Any(b => b.IsKeyboardFocusWithin))
        {
            _ = ToggleRecordAsync();
            e.Handled = true;
        }
    }

    private void ToggleMicrophone()
    {
        var cfg = SettingsService.Current.ScreenRecord;
        cfg.RecordMicrophone = !cfg.RecordMicrophone;
        SettingsService.Save();
        if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = "mic";
        Rebuild();
    }

    private void ToggleSystemAudio()
    {
        var cfg = SettingsService.Current.ScreenRecord;
        cfg.RecordSystemAudio = !cfg.RecordSystemAudio;
        SettingsService.Save();
        if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = "audio";
        Rebuild();
    }

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        Rebuild();
    }

    private void Rebuild()
    {
        bool isLight = EffectiveIsLight;
        var cfg = SettingsService.Current.ScreenRecord;
        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);

        _bar.Children.Clear();
        _toolbarButtons.Clear();
        _controls.Clear();

        void RegisterControl(string key, FrameworkElement el)
        {
            _toolbarButtons.Add(el);
            _controls[key] = el;
        }

        // Back
        var backBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.ChevronLeft, "Back", false, HandleBackClick, isLight, 15);
        RegisterControl("back", backBtn);
        _bar.Children.Add(backBtn);
        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Quick Mic toggle
        var micBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.Mic,
            cfg.RecordMicrophone ? "Microphone: On" : "Microphone: Off",
            cfg.RecordMicrophone,
            ToggleMicrophone, isLight, 15);
        micBtn.Margin = new Thickness(2, 0, 2, 0);
        RegisterControl("mic", micBtn);
        _bar.Children.Add(micBtn);

        // Quick System Audio toggle
        var audioBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.Volume2,
            cfg.RecordSystemAudio ? "System Audio: On" : "System Audio: Off",
            cfg.RecordSystemAudio,
            ToggleSystemAudio, isLight, 15);
        audioBtn.Margin = new Thickness(2, 0, 6, 0);
        RegisterControl("audio", audioBtn);
        _bar.Children.Add(audioBtn);

        // Fixed-width Quality dropdown chip (never shifts pill width)
        string qShort = cfg.CompressionQuality == "Medium" ? "Med" : cfg.CompressionQuality;
        var qChip = ModalChromeBuilder.CreatePillDropdownChip(
            displayText: qShort,
            fixedWidth: 64,
            options: QualityOptions,
            activeValue: cfg.CompressionQuality,
            onPicked: picked =>
            {
                cfg.CompressionQuality = picked;
                cfg.FpsMode = "Device Default";
                SettingsService.Save();
                if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = "quality";
                Rebuild();
            },
            isLight: isLight,
            tooltip: "Recording quality");
        _qualityChip = qChip;
        RegisterControl("quality", qChip);
        _bar.Children.Add(qChip);

        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Red Record / Stop CTA pill
        var recStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        recStack.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = Brushes.White,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        _recLabelTb = new TextBlock
        {
            Text = _recorder.IsRecording
                ? $"{(int)_recorder.Elapsed.TotalMinutes:00}:{_recorder.Elapsed.Seconds:00}"
                : "Record",
            Foreground = Brushes.White,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        recStack.Children.Add(_recLabelTb);

        var recIdle = new SolidColorBrush(Color.FromRgb(0xF2, 0x3D, 0x38));
        var recHover = new SolidColorBrush(Color.FromRgb(0xFF, 0x4F, 0x4A));
        var recBtn = new Border
        {
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(12, 0, 14, 0),
            Background = recIdle,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Child = recStack
        };
        recBtn.MouseEnter += (_, _) => recBtn.Background = recHover;
        recBtn.MouseLeave += (_, _) => recBtn.Background = recIdle;
        recBtn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        recBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; _ = ToggleRecordAsync(); };
        KeyboardNavHelper.MakeInteractive(
            recBtn,
            () => _ = ToggleRecordAsync(),
            isLight,
            accessibleName: _recorder.IsRecording ? "Stop recording" : "Record",
            cornerRadius: 15);
        RegisterControl("record", recBtn);
        _bar.Children.Add(recBtn);

        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Close
        var closeBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.CloseX, "Close", false, HandleCloseClick, isLight, 14);
        RegisterControl("close", closeBtn);
        _bar.Children.Add(closeBtn);

        if (_pendingFocusKey is string key)
        {
            _pendingFocusKey = null;
            if (KeyboardNavHelper.IsKeyboardMode && _controls.TryGetValue(key, out var target))
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () => KeyboardNavHelper.FocusByKeyboard(target));
            }
        }
    }

    private async Task ToggleRecordAsync()
    {
        if (_isStopping) return;
        if (!_recorder.IsRecording)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            Hide();
            _recorder.Start(SettingsService.Current, hwnd);
            _onRecordingStateChanged(true);

            _stopPill = new RecordingControlPillWindow(SettingsService.Current, () => _ = ToggleRecordAsync());
            _stopPill.ShowTopCenter();

            _timer.Start();
            Rebuild();
        }
        else
        {
            _isStopping = true;
            try
            {
                _timer.Stop();
                _stopPill?.Close();
                _stopPill = null;
                string? path = await _recorder.StopAsync();
                _onRecordingStateChanged(false);
                Rebuild();
                if (!string.IsNullOrEmpty(path))
                {
                    GlassToastWindow.ShowIfEnabled(
                        SettingsService.Current,
                        SettingsService.Current.ScreenRecord.Notification,
                        "Recording saved",
                        System.IO.Path.GetFileName(path));
                }
                else if (!string.IsNullOrEmpty(_recorder.LastError))
                {
                    GlassToastWindow.ShowIfEnabled(
                        SettingsService.Current,
                        SettingsService.Current.ScreenRecord.Notification,
                        "Recording failed",
                        _recorder.LastError);
                }
            }
            finally
            {
                _isStopping = false;
            }
        }
    }
}
