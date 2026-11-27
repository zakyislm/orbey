using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;

namespace WindowsAssistiveTouch.UI.Modals;

/// <summary>
/// Lightweight non-activating Liquid Glass toast notification shared across all features.
/// Respects MasterNotifications and per-feature notification toggle.
/// </summary>
public sealed class GlassToastWindow : Window
{
    private readonly DispatcherTimer _closeTimer;

    private GlassToastWindow(AppSettings settings, string title, string? detail)
    {
        LiquidGlassHelper.AttachGlassChrome(this);
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        IsHitTestVisible = false;

        bool isLight = ThemeHelper.ResolveIsLight(settings, backdropIsBright: false);

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        });
        if (!string.IsNullOrWhiteSpace(detail))
        {
            stack.Children.Add(new TextBlock
            {
                Text = detail,
                Foreground = ModalChromeBuilder.TextSecondary(isLight),
                FontSize = 10.5,
                Margin = new Thickness(0, 2, 0, 0),
                MaxWidth = 280,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        Content = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10, 14, 10),
            Background = string.Equals(settings.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase)
                ? ModalChromeBuilder.ResolveShellSurface(settings, isLight)
                : new SolidColorBrush(Color.FromArgb(0xD9, 0x16, 0x16, 0x1C)),
            BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight),
            BorderThickness = new Thickness(1),
            Child = stack
        };

        SourceInitialized += (_, _) => LiquidGlassHelper.ConfigureOverlayWindow(this, noActivate: true);

        _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2400) };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            Close();
        };
    }

    public static void ShowIfEnabled(AppSettings settings, bool featureNotifEnabled, string title, string? detail = null)
    {
        if (!settings.MasterNotifications || !featureNotifEnabled) return;

        Application.Current.Dispatcher.Invoke(() =>
        {
            var toast = new GlassToastWindow(settings, title, detail);
            toast.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var area = SystemParameters.WorkArea;
            double w = toast.DesiredSize.Width > 0 ? toast.DesiredSize.Width : 240;
            double h = toast.DesiredSize.Height > 0 ? toast.DesiredSize.Height : 54;
            toast.Left = area.Right - w - 18;
            toast.Top = area.Bottom - h - 18;
            toast.Show();
            toast._closeTimer.Start();
        });
    }
}
