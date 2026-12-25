using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.ScreenRecord;
using WindowsAssistiveTouch.UI.Overlays;
using WindowsAssistiveTouch.UI.Theme;

namespace WindowsAssistiveTouch.UI.Modals;

/// <summary>
/// Compact Floating Glass Pill for Screen Recording.
/// Layout: [ &lt; ] | [ Mic ] [ Audio ] [ Quality v ] | [ ● Record / Stop ] | [ x ]
/// </summary>
public sealed class ScreenRecordModalWindow : GlassModalWindow
{
    private static readonly string[] Qualities = ["Low", "Medium", "High"];

    private readonly ScreenRecorderService _recorder = new();
    private readonly Action<bool> _onRecordingStateChanged;
    private readonly DispatcherTimer _timer;
    private readonly Border _shell = new();
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock? _recLabelTb;
    private RecordingControlPillWindow? _stopPill;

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

        // Back
        _bar.Children.Add(ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.ChevronLeft, "Back", false, HandleBackClick, isLight, 15));
        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Quick Mic toggle
        var micBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.Mic,
            cfg.RecordMicrophone ? "Microphone: On" : "Microphone: Off",
            cfg.RecordMicrophone,
            () =>
            {
                cfg.RecordMicrophone = !cfg.RecordMicrophone;
                SettingsService.Save();
                Rebuild();
            }, isLight, 15);
        micBtn.Margin = new Thickness(2, 0, 2, 0);
        _bar.Children.Add(micBtn);

        // Quick System Audio toggle
        var audioBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.Volume2,
            cfg.RecordSystemAudio ? "System Audio: On" : "System Audio: Off",
            cfg.RecordSystemAudio,
            () =>
            {
                cfg.RecordSystemAudio = !cfg.RecordSystemAudio;
                SettingsService.Save();
                Rebuild();
            }, isLight, 15);
        audioBtn.Margin = new Thickness(2, 0, 6, 0);
        _bar.Children.Add(audioBtn);

        // Quality selector chip (with chevron-down affordance)
        string qShort = cfg.CompressionQuality == "Medium" ? "Med" : cfg.CompressionQuality;
        var qChip = ModalChromeBuilder.CreatePillSelectorChip(qShort, () =>
        {
            int idx = Array.IndexOf(Qualities, cfg.CompressionQuality);
            cfg.CompressionQuality = Qualities[(idx + 1) % Qualities.Length];
            SettingsService.Save();
            Rebuild();
        }, isLight, "Compression Quality (click to switch)");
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
        _bar.Children.Add(recBtn);

        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Close
        _bar.Children.Add(ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.CloseX, "Close", false, HandleCloseClick, isLight, 14));
    }

    private async Task ToggleRecordAsync()
    {
        if (!_recorder.IsRecording)
        {
            Hide();
            _recorder.Start(SettingsService.Current);
            _onRecordingStateChanged(true);

            _stopPill = new RecordingControlPillWindow(SettingsService.Current, () => _ = ToggleRecordAsync());
            _stopPill.ShowTopCenter();

            _timer.Start();
            Rebuild();
        }
        else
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
        }
    }
}
