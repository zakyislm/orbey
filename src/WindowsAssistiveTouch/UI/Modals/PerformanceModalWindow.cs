using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.Performance;

namespace WindowsAssistiveTouch.UI.Modals;

public sealed class PerformanceModalWindow : GlassModalWindow
{
    private static readonly string[] Tabs = ["Overview", "Internet", "Top Apps"];

    private readonly PerformanceMonitorService _monitor = new();
    private readonly DispatcherTimer _timer;
    private readonly Border _shell = new();
    private readonly Border _headerHost = new();
    private readonly Border _tabsHost = new();
    private readonly ScrollViewer _scroll = new();
    private readonly StackPanel _body = new();

    private string _activeTab = "Overview";
    private PerformanceSnapshot? _latest;

    public PerformanceModalWindow(SettingsService settingsService, Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: false)
    {
        Width = 380;
        Height = 400;
        SizeToContent = SizeToContent.Manual;

        _shell.CornerRadius = new CornerRadius(16);
        _shell.BorderThickness = new Thickness(1);
        _shell.ClipToBounds = true;

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _headerHost.Padding = new Thickness(16, 16, 16, 0);
        Grid.SetRow(_headerHost, 0);
        layout.Children.Add(_headerHost);

        _tabsHost.Padding = new Thickness(16, 0, 16, 12);
        Grid.SetRow(_tabsHost, 1);
        layout.Children.Add(_tabsHost);

        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.Focusable = false;
        _scroll.FocusVisualStyle = null;
        _scroll.Padding = new Thickness(16, 0, 4, 16);
        _scroll.Content = _body;
        Grid.SetRow(_scroll, 2);
        layout.Children.Add(_scroll);

        _shell.Child = layout;
        Content = WrapWithGlassBackdrop(_shell);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, settingsService.Current.Performance.RefreshIntervalSec)) };
        _timer.Tick += (_, _) => SampleAndRender();

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, SettingsService.Current.Performance.RefreshIntervalSec));
                SampleAndRender();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        };

        Rebuild();
    }

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, SettingsService.Current.Performance.RefreshIntervalSec));
        Rebuild();
    }

    private void SampleAndRender()
    {
        var cfg = SettingsService.Current.Performance;
        _latest = _monitor.Sample(cfg.AutoPing, cfg.PingHost, _activeTab == "Top Apps" && cfg.ShowTopApplication);
        Rebuild();
    }

    private void Rebuild()
    {
        bool isLight = EffectiveIsLight;
        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);

        _headerHost.Child = ModalChromeBuilder.BuildHeader("Performance", HandleBackClick, HandleCloseClick, BeginWindowDrag, isLight);

        var seg = ModalChromeBuilder.CreateSegmentedControl(Tabs, _activeTab, picked =>
        {
            _activeTab = picked;
            _scroll.ScrollToTop();
            SampleAndRender();
        }, isLight);
        seg.HorizontalAlignment = HorizontalAlignment.Left;
        _tabsHost.Child = seg;

        _body.Children.Clear();
        if (_latest is null) return;

        var cfg = SettingsService.Current.Performance;
        switch (_activeTab)
        {
            case "Overview":
                if (cfg.ShowProcessor)
                    AddMeterCard("Processor (CPU)", $"{_latest.CpuPercent:0}%", _latest.CpuPercent / 100.0, null, isLight);
                if (cfg.ShowMemory)
                    AddMeterCard("Memory (RAM)", $"{_latest.RamPercent:0}%", _latest.RamPercent / 100.0, $"{_latest.RamUsedGb:0.0} / {_latest.RamTotalGb:0.0} GB", isLight);
                if (cfg.ShowDisk)
                    AddMeterCard("System Disk", $"{_latest.DiskPercent:0}%", _latest.DiskPercent / 100.0, $"{_latest.DiskUsedGb:0} / {_latest.DiskTotalGb:0} GB", isLight);
                if (cfg.ShowInternet)
                {
                    string dl = PerformanceMonitorService.FormatSpeed(_latest.DownloadBytesPerSec, cfg.InternetSpeedUnit);
                    string ul = PerformanceMonitorService.FormatSpeed(_latest.UploadBytesPerSec, cfg.InternetSpeedUnit);
                    string ping = _latest.PingMs.HasValue ? $"{_latest.PingMs} ms" : "—";
                    AddStatCard("Network", $"↓ {dl}  ·  ↑ {ul}", $"{_latest.ActiveInterface} · Ping {ping}", isLight);
                }
                break;

            case "Internet":
                string down = PerformanceMonitorService.FormatSpeed(_latest.DownloadBytesPerSec, cfg.InternetSpeedUnit);
                string up = PerformanceMonitorService.FormatSpeed(_latest.UploadBytesPerSec, cfg.InternetSpeedUnit);
                AddStatCard("Download", down, _latest.ActiveInterface, isLight);
                AddStatCard("Upload", up, $"Unit: {cfg.InternetSpeedUnit}", isLight);
                AddStatCard($"Ping ({cfg.PingHost})", _latest.PingMs.HasValue ? $"{_latest.PingMs} ms" : "Offline", cfg.AutoPing ? "Auto ping active" : "Auto ping paused", isLight);
                break;

            case "Top Apps":
                if (!cfg.ShowTopApplication || _latest.TopApps.Count == 0)
                {
                    _body.Children.Add(new TextBlock
                    {
                        Text = "No active applications reported",
                        Foreground = ModalChromeBuilder.TextMuted(isLight),
                        FontSize = 11.5,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 40, 0, 0)
                    });
                }
                else
                {
                    double maxMb = Math.Max(1, _latest.TopApps[0].MemoryMb);
                    foreach (var app in _latest.TopApps)
                    {
                        AddMeterCard(app.Name, $"{app.MemoryMb:0} MB", app.MemoryMb / maxMb, null, isLight);
                    }
                }
                break;
        }
    }

    private void AddMeterCard(string title, string value, double ratio, string? detail, bool isLight)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var stack = new StackPanel();
        var top = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        top.Children.Add(new TextBlock { Text = title, Foreground = ModalChromeBuilder.TextPrimary(isLight), FontSize = 11.5, FontWeight = FontWeights.Medium });
        top.Children.Add(new TextBlock { Text = value, Foreground = ModalChromeBuilder.TextPrimary(isLight), FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right });
        stack.Children.Add(top);

        var track = new Grid { Height = 5 };
        track.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(2.5),
            Background = ModalChromeBuilder.SliderTrack(isLight)
        });
        var fill = new Border
        {
            CornerRadius = new CornerRadius(2.5),
            Background = ModalChromeBuilder.AccentFill(isLight),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        double clamped = Math.Clamp(ratio, 0.02, 1.0);
        track.SizeChanged += (_, _) => fill.Width = Math.Max(4, track.ActualWidth * clamped);
        track.Children.Add(fill);
        stack.Children.Add(track);

        if (!string.IsNullOrWhiteSpace(detail))
        {
            stack.Children.Add(new TextBlock
            {
                Text = detail,
                Foreground = ModalChromeBuilder.TextMuted(isLight),
                FontSize = 10,
                Margin = new Thickness(0, 5, 0, 0)
            });
        }

        card.Child = stack;
        _body.Children.Add(card);
    }

    private void AddStatCard(string title, string value, string? detail, bool isLight)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var stack = new StackPanel();
        var top = new Grid();
        top.Children.Add(new TextBlock { Text = title, Foreground = ModalChromeBuilder.TextPrimary(isLight), FontSize = 11.5, FontWeight = FontWeights.Medium });
        top.Children.Add(new TextBlock { Text = value, Foreground = ModalChromeBuilder.TextPrimary(isLight), FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right });
        stack.Children.Add(top);

        if (!string.IsNullOrWhiteSpace(detail))
        {
            stack.Children.Add(new TextBlock
            {
                Text = detail,
                Foreground = ModalChromeBuilder.TextMuted(isLight),
                FontSize = 10,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        card.Child = stack;
        _body.Children.Add(card);
    }
}
