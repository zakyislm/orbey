using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Winch.Core.Settings;
using Winch.Features.Performance;

namespace Winch.UI.Modals;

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
    private readonly Canvas[] _sparkCanvases = new Canvas[3];
    private Grid? _bentoGrid;
    private bool _lastHasSecondRow = true;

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
        : base(settingsService, onBackToPopup, noActivate: false, cornerRadius: 24)
    {
        Width = 380;
        Height = 314;
        SizeToContent = SizeToContent.Manual;

        _shell.CornerRadius = new CornerRadius(24);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(16, 10, 16, 16);
        _shell.ClipToBounds = true;

        BuildStaticBentoLayout();
        Content = WrapWithGlassBackdrop(_shell);
        EnableUserResize(ModalResizeAxes.Both, minWidth: 344, minHeight: 294);
        ApplyVisualTheme();

        int initMs = SettingsService.Current.Performance.RefreshIntervalSec <= 0
            ? 500
            : Math.Clamp(SettingsService.Current.Performance.RefreshIntervalSec * 1000, 500, 5000);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(initMs) };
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

        PreviewKeyDown += (_, e) =>
        {
            if (e.Handled) return;
            if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.None)
            {
                SampleAndUpdateLive();
                e.Handled = true;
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
        _bentoGrid = bento;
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
            Padding = new Thickness(12, 9, 12, 9),
            ClipToBounds = true
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var titleTb = new TextBlock { Text = title, FontSize = 10.5, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 6, 0) };
        var subTb = new TextBlock { Text = subInit, FontSize = 9.0, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _cardTitles[idx] = titleTb;
        _cardSubs[idx] = subTb;
        Grid.SetColumn(titleTb, 0);
        Grid.SetColumn(subTb, 1);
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
            MinHeight = 18,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ClipToBounds = true
        };
        _sparkCanvases[idx] = canvas;
        canvas.SizeChanged += (_, _) => RedrawAllSparklines();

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
            Padding = new Thickness(12, 9, 12, 8),
            ClipToBounds = true
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        var titleTb = new TextBlock { Text = "Top apps", FontSize = 10.5, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Left };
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
        _headerHost.Child = ModalChromeBuilder.BuildHeader("Performance", HandleBackClick, HandleCloseClick, BeginWindowDrag, isLight, showGrabber: true);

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

        ApplyPerformanceSettings();
        RenderTopApps(_lastTopApps, isLight);
        if (IsVisible) SampleAndUpdateLive();
    }

    private void ApplyPerformanceSettings()
    {
        var cfg = SettingsService.Current.Performance;
        if (_timer is not null)
        {
            int ms = cfg.RefreshIntervalSec <= 0 ? 500 : Math.Clamp(cfg.RefreshIntervalSec * 1000, 500, 5000);
            var desired = TimeSpan.FromMilliseconds(ms);
            if (_timer.Interval != desired) _timer.Interval = desired;
        }

        if (_bentoGrid is null) return;
        bool[] vis = [cfg.ShowProcessor, cfg.ShowMemory, cfg.ShowInternet, cfg.ShowTopApplication];
        var activeCards = new List<Border>(4);
        for (int i = 0; i < 4; i++)
        {
            _cards[i].Visibility = vis[i] ? Visibility.Visible : Visibility.Collapsed;
            if (vis[i]) activeCards.Add(_cards[i]);
        }

        // Reflow visible cards cleanly without empty holes
        for (int idx = 0; idx < activeCards.Count; idx++)
        {
            Grid.SetRow(activeCards[idx], (idx / 2) * 2);
            Grid.SetColumn(activeCards[idx], (idx % 2) * 2);
            Grid.SetColumnSpan(activeCards[idx], activeCards.Count == 1 ? 3 : 1);
        }

        bool hasSecondRow = activeCards.Count > 2;
        _bentoGrid.RowDefinitions[1].Height = hasSecondRow ? new GridLength(12) : new GridLength(0);
        _bentoGrid.RowDefinitions[2].Height = hasSecondRow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        MinHeight = hasSecondRow ? 294 : 178;
        if (Height < MinHeight) Height = MinHeight;
        if (!HasUserResized || hasSecondRow != _lastHasSecondRow)
        {
            double targetH = hasSecondRow ? 314 : 186;
            if (Math.Abs(Height - targetH) > 0.5)
            {
                Height = targetH;
                if (IsVisible) _ = GlassBackdrop.RefreshBehindVisibleWindowAsync();
            }
        }
        _lastHasSecondRow = hasSecondRow;
    }

    private void SampleAndUpdateLive()
    {
        var cfg = SettingsService.Current.Performance;
        // Refresh Top Apps every 4th tick (~2s) so Process.GetProcesses stays super light while sparklines run at 500ms!
        bool refreshApps = (_tickCount % 4 == 0) || _lastTopApps.Count == 0;
        _tickCount++;

        var snap = _monitor.Sample(cfg.AutoPing, cfg.PingHost, refreshApps);

        // Store raw un-normalized values so the whole 24-point sparkline window auto-scales dynamically
        if (_tickCount == 1)
        {
            Array.Fill(_cpuHist, snap.CpuPercent);
            Array.Fill(_memHist, snap.RamPercent);
            Array.Fill(_downHist, snap.DownloadBytesPerSec);
            Array.Fill(_upHist, snap.UploadBytesPerSec);
        }
        else
        {
            PushSample(_cpuHist, snap.CpuPercent);
            PushSample(_memHist, snap.RamPercent);
            PushSample(_downHist, snap.DownloadBytesPerSec);
            PushSample(_upHist, snap.UploadBytesPerSec);
        }

        // Update hero numbers & subtitles in-place
        _cardHeroes[0].Text = $"{snap.CpuPercent:0}%";
        _cardSubs[0].Text = snap.CpuPercent >= 75 ? "High" : "Active";

        _cardHeroes[1].Text = $"{snap.RamUsedGb.ToString("0.0", CultureInfo.InvariantCulture)} GB";
        _cardSubs[1].Text = $"{snap.RamPercent:0}% \u00B7 {snap.RamTotalGb:0} GB";

        _cardHeroes[2].Text = snap.PingMs.HasValue ? $"{snap.PingMs.Value} ms" : "-- ms";
        string dn = FormatCompactSpeed(snap.DownloadBytesPerSec, cfg.InternetSpeedUnit);
        string up = FormatCompactSpeed(snap.UploadBytesPerSec, cfg.InternetSpeedUnit);
        _cardSubs[2].Text = $"↓{dn} ↑{up}";

        RedrawAllSparklines();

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

    private void RedrawAllSparklines()
    {
        if (_sparkCanvases[0] is null) return;

        // CPU: 0-based auto-ceiling (min 25%, max 100%) so low loads read cleanly while spikes scale up
        double cpuMax = Math.Clamp(Math.Max(25.0, _cpuHist.Max() * 1.25), 25.0, 100.0);
        UpdateSparkline(_cpuHist, 0.0, cpuMax, _sparkCanvases[0], _cpuLine, _cpuArea, _cpuDot);

        // Memory: zoomed rolling window (min 2% span) so live MB allocations/frees show real movement
        double memLo = _memHist.Min();
        double memHi = _memHist.Max();
        double memSpan = memHi - memLo;
        double memPad = Math.Max(0.8, memSpan * 0.35);
        double memMin = Math.Max(0.0, memLo - memPad);
        double memMax = Math.Min(100.0, memHi + memPad);
        if (memMax - memMin < 1.6)
        {
            double mid = (memLo + memHi) * 0.5;
            memMin = Math.Max(0.0, mid - 0.8);
            memMax = Math.Min(100.0, memMin + 1.6);
        }
        UpdateSparkline(_memHist, memMin, memMax, _sparkCanvases[1], _memLine, _memArea, _memDot);

        // Network: shared rolling auto-ceiling (min 4 KB/s) so both light traffic (3 KB/s) and heavy downloads graph dynamically
        double netPeak = Math.Max(_downHist.Max(), _upHist.Max());
        double netCeiling = Math.Max(4096.0, netPeak * 1.25);
        UpdateSparkline(_downHist, 0.0, netCeiling, _sparkCanvases[2], _downLine, _downArea, _downDot);
        UpdateSparkline(_upHist, 0.0, netCeiling, _sparkCanvases[2], _upLine, null, _upDot);
    }

    private static void UpdateSparkline(
        double[] rawBuffer, double minVal, double maxVal,
        Canvas canvas, Polyline line, Polygon? area, Ellipse dot)
    {
        double w = canvas.ActualWidth > 4 ? canvas.ActualWidth : GraphW;
        double h = canvas.ActualHeight > 4 ? canvas.ActualHeight : GraphH;

        const double padX = 3.0;
        const double padTop = 3.0;
        const double padBot = 3.0;
        double usableW = Math.Max(1.0, w - (padX * 2));
        double usableH = Math.Max(1.0, h - padTop - padBot);
        double range = Math.Max(1e-6, maxVal - minVal);

        var pts = new PointCollection(rawBuffer.Length);
        for (int i = 0; i < rawBuffer.Length; i++)
        {
            double norm = Math.Clamp((rawBuffer[i] - minVal) / range, 0.03, 1.0);
            double x = padX + (i / (double)(rawBuffer.Length - 1)) * usableW;
            double y = padTop + (1.0 - norm) * usableH;
            pts.Add(new Point(x, y));
        }
        line.Points = pts;

        if (area is not null)
        {
            var areaPts = new PointCollection(pts);
            areaPts.Add(new Point(padX + usableW, h));
            areaPts.Add(new Point(padX, h));
            area.Points = areaPts;
        }

        var last = pts[^1];
        Canvas.SetLeft(dot, Math.Clamp(last.X - (dot.Width / 2.0), 0, Math.Max(0, w - dot.Width)));
        Canvas.SetTop(dot, Math.Clamp(last.Y - (dot.Height / 2.0), 0, Math.Max(0, h - dot.Height)));
    }

    private static string FormatCompactSpeed(double bytesPerSec, string unit)
    {
        if (string.Equals(unit, "MBps", StringComparison.Ordinal) || string.Equals(unit, "MB/s", StringComparison.Ordinal))
        {
            double mbs = bytesPerSec / (1024.0 * 1024.0);
            return mbs >= 1 ? $"{mbs:0.0}M" : $"{bytesPerSec / 1024.0:0}K";
        }
        double mbps = (bytesPerSec * 8.0) / 1_000_000.0;
        return mbps >= 1 ? $"{mbps:0.0}M" : $"{(bytesPerSec * 8.0) / 1000.0:0}K";
    }
}
