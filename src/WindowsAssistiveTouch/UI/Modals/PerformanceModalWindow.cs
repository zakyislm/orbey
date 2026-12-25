using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.Performance;

namespace WindowsAssistiveTouch.UI.Modals;

/// <summary>
/// 2x2 Bento Performance Dashboard with real-time in-place Sparkline Area Graphs (zero UI rebuild lag).
/// Cards: CPU | Memory | Network (Hero Latency + ↓/↑ speed + Dual Green/Amber Sparkline) | Top Apps (Real Icons + Usage %).
/// </summary>
public sealed class PerformanceModalWindow : GlassModalWindow
{
    private const int HistoryPoints = 24;
    private const double GraphW = 144.0;
    private const double GraphH = 32.0;

    private static readonly Color CpuColor = Color.FromRgb(0x61, 0xB8, 0xFF);
    private static readonly Color MemColor = Color.FromRgb(0xA6, 0x8C, 0xFA);
    private static readonly Color DownColor = Color.FromRgb(0x40, 0xD9, 0x94);
    private static readonly Color UpColor = Color.FromRgb(0xFA, 0xB8, 0x47);

    private readonly PerformanceMonitorService _monitor = new();
    private readonly DispatcherTimer _timer;
    private readonly Border _shell = new();
    private readonly Border _headerHost = new();

    private readonly double[] _cpuHist = new double[HistoryPoints];
    private readonly double[] _memHist = new double[HistoryPoints];
    private readonly double[] _downHist = new double[HistoryPoints];
    private readonly double[] _upHist = new double[HistoryPoints];
    private int _tickCount;

    // Live in-place UI references (updated every 500ms without rebuilding visual tree)
    private readonly Border[] _cards = new Border[4];
    private readonly TextBlock[] _cardTitles = new TextBlock[4];
    private readonly TextBlock[] _cardSubs = new TextBlock[4];
    private readonly TextBlock[] _cardHeroes = new TextBlock[3];

    private readonly Polyline _cpuLine = new();
    private readonly Polygon _cpuArea = new();
    private readonly Ellipse _cpuDot = new();

    private readonly Polyline _memLine = new();
    private readonly Polygon _memArea = new();
    private readonly Ellipse _memDot = new();

    private readonly Polyline _downLine = new();
    private readonly Polygon _downArea = new();
    private readonly Ellipse _downDot = new();
    private readonly Polyline _upLine = new();
    private readonly Ellipse _upDot = new();

    private readonly StackPanel _topAppsList = new();
    private IReadOnlyList<TopAppInfo> _lastTopApps = [];

    public PerformanceModalWindow(SettingsService settingsService, Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: false)
    {
        Width = 380;
        Height = 308;
        SizeToContent = SizeToContent.Manual;

        _shell.CornerRadius = new CornerRadius(16);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(16);
        _shell.ClipToBounds = true;

        BuildStaticBentoLayout();
        Content = WrapWithGlassBackdrop(_shell);
        ApplyVisualTheme();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => SampleAndUpdateLive();

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                SampleAndUpdateLive();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        };
    }

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        ApplyVisualTheme();
    }

    private void BuildStaticBentoLayout()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        Grid.SetRow(_headerHost, 0);
        root.Children.Add(_headerHost);

        var bento = new Grid();
        bento.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bento.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        bento.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bento.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        bento.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
        bento.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Card 0: CPU
        _cards[0] = BuildSparklineCard(0, "CPU", "0%", "Active", CpuColor, _cpuLine, _cpuArea, _cpuDot);
        Grid.SetRow(_cards[0], 0);
        Grid.SetColumn(_cards[0], 0);
        bento.Children.Add(_cards[0]);

        // Card 1: Memory
        _cards[1] = BuildSparklineCard(1, "Memory", "0.0 GB", "0%", MemColor, _memLine, _memArea, _memDot);
        Grid.SetRow(_cards[1], 0);
        Grid.SetColumn(_cards[1], 2);
        bento.Children.Add(_cards[1]);

        // Card 2: Network (Hero = Latency, Minor = ↓/↑ speed, Dual sparkline Download + Upload)
        _cards[2] = BuildSparklineCard(2, "Network", "-- ms", "↓0  ↑0", DownColor, _downLine, _downArea, _downDot, _upLine, _upDot, UpColor);
        Grid.SetRow(_cards[2], 2);
        Grid.SetColumn(_cards[2], 0);
        bento.Children.Add(_cards[2]);

        // Card 3: Top Apps (Real App Icons + Usage %)
        _cards[3] = BuildTopAppsCard();
        Grid.SetRow(_cards[3], 2);
        Grid.SetColumn(_cards[3], 2);
        bento.Children.Add(_cards[3]);

        Grid.SetRow(bento, 1);
        root.Children.Add(bento);
        _shell.Child = root;
    }

    private Border BuildSparklineCard(
        int idx, string title, string heroInit, string subInit, Color accent,
        Polyline line, Polygon area, Ellipse dot,
        Polyline? line2 = null, Ellipse? dot2 = null, Color? accent2 = null)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10)
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new Grid();
        var titleTb = new TextBlock { Text = title, FontSize = 10.5, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Left };
        var subTb = new TextBlock { Text = subInit, FontSize = 9.0, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 92 };
        _cardTitles[idx] = titleTb;
        _cardSubs[idx] = subTb;
        top.Children.Add(titleTb);
        top.Children.Add(subTb);
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        var heroTb = new TextBlock
        {
            Text = heroInit,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 3, 0, 4)
        };
        _cardHeroes[idx] = heroTb;
        Grid.SetRow(heroTb, 1);
        grid.Children.Add(heroTb);

        var canvas = new Canvas
        {
            Width = GraphW,
            Height = GraphH,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            ClipToBounds = false
        };

        area.Fill = new SolidColorBrush(Color.FromArgb(0x2B, accent.R, accent.G, accent.B));
        line.Stroke = new SolidColorBrush(accent);
        line.StrokeThickness = 1.7;
        line.StrokeLineJoin = PenLineJoin.Round;
        line.StrokeStartLineCap = PenLineCap.Round;
        line.StrokeEndLineCap = PenLineCap.Round;

        dot.Width = 5;
        dot.Height = 5;
        dot.Fill = new SolidColorBrush(accent);

        canvas.Children.Add(area);
        canvas.Children.Add(line);
        canvas.Children.Add(dot);

        if (line2 is not null && dot2 is not null && accent2.HasValue)
        {
            var c2 = accent2.Value;
            line2.Stroke = new SolidColorBrush(Color.FromArgb(0xE0, c2.R, c2.G, c2.B));
            line2.StrokeThickness = 1.4;
            line2.StrokeLineJoin = PenLineJoin.Round;
            line2.StrokeStartLineCap = PenLineCap.Round;
            line2.StrokeEndLineCap = PenLineCap.Round;

            dot2.Width = 4;
            dot2.Height = 4;
            dot2.Fill = new SolidColorBrush(c2);

            canvas.Children.Add(line2);
            canvas.Children.Add(dot2);
        }

        Grid.SetRow(canvas, 2);
        grid.Children.Add(canvas);

        card.Child = grid;
        return card;
    }

    private Border BuildTopAppsCard()
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 8)
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        var titleTb = new TextBlock { Text = "Top Apps", FontSize = 10.5, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Left };
        var subTb = new TextBlock { Text = "Usage", FontSize = 9.0, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _cardTitles[3] = titleTb;
        _cardSubs[3] = subTb;
        top.Children.Add(titleTb);
        top.Children.Add(subTb);
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        _topAppsList.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(_topAppsList, 1);
        grid.Children.Add(_topAppsList);

        card.Child = grid;
        return card;
    }

    private void ApplyVisualTheme()
    {
        bool isLight = EffectiveIsLight;
        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);
        _headerHost.Child = ModalChromeBuilder.BuildHeader("Performance", HandleBackClick, HandleCloseClick, BeginWindowDrag, isLight);

        var rowBg = ModalChromeBuilder.SurfaceRow(isLight);
        var rim = ModalChromeBuilder.GlassCardRim(isLight);
        var fgPrimary = ModalChromeBuilder.TextPrimary(isLight);
        var fgSecondary = ModalChromeBuilder.TextSecondary(isLight);
        var fgMuted = ModalChromeBuilder.TextMuted(isLight);

        for (int i = 0; i < 4; i++)
        {
            _cards[i].Background = rowBg;
            _cards[i].BorderBrush = rim;
            _cardTitles[i].Foreground = fgSecondary;
            _cardSubs[i].Foreground = fgMuted;
        }
        for (int i = 0; i < 3; i++)
        {
            _cardHeroes[i].Foreground = fgPrimary;
        }

        RenderTopApps(_lastTopApps, isLight);
    }

    private void SampleAndUpdateLive()
    {
        var cfg = SettingsService.Current.Performance;
        // Refresh Top Apps every 4th tick (~2s) so Process.GetProcesses stays super light while sparklines run at 500ms!
        bool refreshApps = (_tickCount % 4 == 0) || _lastTopApps.Count == 0;
        _tickCount++;

        var snap = _monitor.Sample(cfg.AutoPing, cfg.PingHost, refreshApps);

        // Shift rolling 24-point sparkline buffers
        PushSample(_cpuHist, Math.Clamp(snap.CpuPercent / 100.0, 0.02, 1.0));
        PushSample(_memHist, Math.Clamp(snap.RamPercent / 100.0, 0.02, 1.0));

        // Auto-scale network graph cleanly (min ceiling 1 MB/s = 8 Mbps so idle stays low & bursts fill nicely)
        double downPeak = Math.Max(1024.0 * 1024.0, Math.Max(snap.DownloadBytesPerSec, _downHist.Max() * 1024.0 * 1024.0));
        double upPeak = Math.Max(512.0 * 1024.0, snap.UploadBytesPerSec);
        double netCeiling = Math.Max(downPeak, upPeak);
        PushSample(_downHist, Math.Clamp(snap.DownloadBytesPerSec / netCeiling, 0.03, 1.0));
        PushSample(_upHist, Math.Clamp(snap.UploadBytesPerSec / netCeiling, 0.02, 1.0));

        // Update hero numbers & subtitles in-place
        _cardHeroes[0].Text = $"{snap.CpuPercent:0}%";
        _cardSubs[0].Text = snap.CpuPercent >= 75 ? "High" : "Active";

        _cardHeroes[1].Text = $"{snap.RamUsedGb:0.1} GB";
        _cardSubs[1].Text = $"{snap.RamPercent:0}% · {snap.RamTotalGb:0} GB";

        _cardHeroes[2].Text = snap.PingMs.HasValue ? $"{snap.PingMs.Value} ms" : "-- ms";
        string dn = FormatCompactSpeed(snap.DownloadBytesPerSec, cfg.InternetSpeedUnit);
        string up = FormatCompactSpeed(snap.UploadBytesPerSec, cfg.InternetSpeedUnit);
        _cardSubs[2].Text = $"↓{dn} ↑{up}";

        UpdateSparkline(_cpuHist, _cpuLine, _cpuArea, _cpuDot);
        UpdateSparkline(_memHist, _memLine, _memArea, _memDot);
        UpdateSparkline(_downHist, _downLine, _downArea, _downDot);
        UpdateSparkline(_upHist, _upLine, null, _upDot);

        if (refreshApps && snap.TopApps.Count > 0)
        {
            _lastTopApps = snap.TopApps;
            RenderTopApps(_lastTopApps, EffectiveIsLight);
        }
    }

    private void RenderTopApps(IReadOnlyList<TopAppInfo> apps, bool isLight)
    {
        _topAppsList.Children.Clear();
        var fgPrimary = ModalChromeBuilder.TextPrimary(isLight);
        var fgSecondary = ModalChromeBuilder.TextSecondary(isLight);
        var badgeBg = ModalChromeBuilder.SurfaceHover(isLight);

        foreach (var app in apps.Take(3))
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            UIElement iconEl = app.Icon is not null
                ? new Image { Source = app.Icon, Width = 16, Height = 16, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left }
                : new Border
                {
                    Width = 16,
                    Height = 16,
                    CornerRadius = new CornerRadius(4),
                    Background = badgeBg,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = app.Name.Length > 0 ? app.Name[..1].ToUpperInvariant() : "•",
                        Foreground = fgPrimary,
                        FontSize = 9,
                        FontWeight = FontWeights.Bold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
            Grid.SetColumn(iconEl, 0);
            row.Children.Add(iconEl);

            var nameTb = new TextBlock
            {
                Text = app.Name,
                Foreground = fgPrimary,
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 6, 0)
            };
            Grid.SetColumn(nameTb, 1);
            row.Children.Add(nameTb);

            var pctTb = new TextBlock
            {
                Text = $"{app.UsagePercent:0}%",
                Foreground = fgSecondary,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(pctTb, 2);
            row.Children.Add(pctTb);

            _topAppsList.Children.Add(row);
        }
    }

    private static void PushSample(double[] buffer, double value)
    {
        Array.Copy(buffer, 1, buffer, 0, buffer.Length - 1);
        buffer[^1] = value;
    }

    private static void UpdateSparkline(double[] buffer, Polyline line, Polygon? area, Ellipse dot)
    {
        var pts = new PointCollection(buffer.Length);
        for (int i = 0; i < buffer.Length; i++)
        {
            double x = (i / (double)(buffer.Length - 1)) * GraphW;
            double y = (1.0 - Math.Clamp(buffer[i], 0.02, 1.0)) * (GraphH - 3) + 1.5;
            pts.Add(new Point(x, y));
        }
        line.Points = pts;

        if (area is not null)
        {
            var areaPts = new PointCollection(pts);
            areaPts.Add(new Point(GraphW, GraphH));
            areaPts.Add(new Point(0, GraphH));
            area.Points = areaPts;
        }

        var last = pts[^1];
        Canvas.SetLeft(dot, last.X - (dot.Width / 2.0));
        Canvas.SetTop(dot, last.Y - (dot.Height / 2.0));
    }

    private static string FormatCompactSpeed(double bytesPerSec, string unit)
    {
        if (string.Equals(unit, "MB/s", StringComparison.OrdinalIgnoreCase))
        {
            double mbs = bytesPerSec / (1024.0 * 1024.0);
            return mbs >= 1 ? $"{mbs:0.0}M" : $"{bytesPerSec / 1024.0:0}K";
        }
        double mbps = (bytesPerSec * 8.0) / 1_000_000.0;
        return mbps >= 1 ? $"{mbps:0.0}M" : $"{(bytesPerSec * 8.0) / 1000.0:0}K";
    }
}
