using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.ScreenRecord;
using WindowsAssistiveTouch.UI.Overlays;

namespace WindowsAssistiveTouch.UI.Modals;

public sealed class ScreenRecordModalWindow : GlassModalWindow
{
    private readonly ScreenRecorderService _recorder = new();
    private readonly Action<bool> _onRecordingStateChanged;
    private readonly DispatcherTimer _timer;
    private readonly Border _shell = new();
    private readonly StackPanel _stack = new();
    private TextBlock? _statusTb;
    private RecordingControlPillWindow? _stopPill;

    public ScreenRecordModalWindow(
        SettingsService settingsService,
        Action onBackToPopup,
        Action<bool> onRecordingStateChanged)
        : base(settingsService, onBackToPopup, noActivate: false)
    {
        _onRecordingStateChanged = onRecordingStateChanged;
        MinWidth = 320;
        SizeToContent = SizeToContent.WidthAndHeight;

        _shell.CornerRadius = new CornerRadius(16);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(16);
        _shell.Child = _stack;
        Content = WrapWithGlassBackdrop(_shell);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) =>
        {
            if (_recorder.IsRecording)
            {
                var el = _recorder.Elapsed;
                if (_statusTb is not null) _statusTb.Text = $"REC  {(int)el.TotalMinutes:00}:{el.Seconds:00}";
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
        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);

        _stack.Children.Clear();
        _stack.Children.Add(ModalChromeBuilder.BuildHeader("Record", HandleBackClick, HandleCloseClick, BeginWindowDrag, isLight));

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _statusTb = new TextBlock
        {
            Text = _recorder.IsRecording
                ? $"REC  {(int)_recorder.Elapsed.TotalMinutes:00}:{_recorder.Elapsed.Seconds:00}"
                : $"Quality: {SettingsService.Current.ScreenRecord.CompressionQuality}",
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_statusTb, 0);
        row.Children.Add(_statusTb);

        var actionBtn = ModalChromeBuilder.CreatePillButton(
            _recorder.IsRecording ? "Stop" : "Start",
            true,
            () => _ = ToggleRecordAsync(),
            isLight);
        Grid.SetColumn(actionBtn, 1);
        row.Children.Add(actionBtn);

        _stack.Children.Add(row);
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
                    Path.GetFileName(path));
            }
        }
    }
}
