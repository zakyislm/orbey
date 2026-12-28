using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Winch.Core.Settings;
using Winch.Core.Win32;
using Winch.UI.Modals;

namespace Winch.UI.Overlays;

/// <summary>
/// Compact floating Stop bar shown at top-center while Screen Record is active.
/// Uses WDA_EXCLUDEFROMCAPTURE so it never appears inside the recorded video.
/// </summary>
public sealed class RecordingControlPillWindow : Window
{
    private readonly TextBlock _timerTb = new();

    public RecordingControlPillWindow(AppSettings settings, Action onStop)
    {
        LiquidGlassHelper.AttachGlassChrome(this);
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;

        bool isLight = ThemeHelper.ResolveIsLight(settings, backdropIsBright: false);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        row.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });

        _timerTb.Text = "REC 00:00";
        _timerTb.Foreground = ModalChromeBuilder.TextPrimary(isLight);
        _timerTb.FontSize = 11.5;
        _timerTb.FontWeight = FontWeights.SemiBold;
        _timerTb.Margin = new Thickness(0, 0, 12, 0);
        _timerTb.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(_timerTb);

        var stopBtn = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 4, 10, 4),
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)),
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = "Stop",
                Foreground = Brushes.White,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            }
        };
        stopBtn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        stopBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; onStop(); };
        Theme.KeyboardNavHelper.MakeInteractive(stopBtn, onStop, isLight: false, accessibleName: "Stop recording", cornerRadius: 7);
        row.Children.Add(stopBtn);

        Theme.KeyboardNavHelper.AttachWindow(this);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Handled) return;
            if (e.Key is Key.Escape or Key.Space or Key.Enter)
            {
                e.Handled = true;
                onStop();
            }
        };

        var shell = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 6, 8, 6),
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x16, 0x16, 0x1C)),
            BorderBrush = ModalChromeBuilder.GlassRimBrush(false),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.SizeAll,
            Child = row
        };
        shell.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        };

        Content = shell;

        SourceInitialized += (_, _) =>
        {
            LiquidGlassHelper.ConfigureOverlayWindow(this, noActivate: true);
            LiquidGlassHelper.SetExcludeFromCapture(this, true);
        };
    }

    public void UpdateElapsed(TimeSpan elapsed)
    {
        _timerTb.Text = $"REC {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
    }

    public void ShowTopCenter()
    {
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var area = SystemParameters.WorkArea;
        double w = DesiredSize.Width > 0 ? DesiredSize.Width : 170;
        Left = area.Left + (area.Width - w) / 2;
        Top = area.Top + 14;
        Show();
    }
}
