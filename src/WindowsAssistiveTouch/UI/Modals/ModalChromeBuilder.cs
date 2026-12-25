using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace WindowsAssistiveTouch.UI.Modals;

public static class ModalChromeBuilder
{
    /// <summary>
    /// Resolves outer shell background for either Liquid Glass (ultra-sheer sheen) or Solid (custom hex + opacity).
    /// </summary>
    public static Brush ResolveShellSurface(Core.Settings.AppSettings settings, bool isLight)
    {
        if (string.Equals(settings.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase))
        {
            var baseColor = Core.Settings.ThemeHelper.ParseHexColor(settings.SolidColorHex);
            byte alpha = (byte)Math.Round(Math.Clamp(settings.SolidOpacity, 0.20, 1.0) * 255);
            return new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
        }

        return GlassSurfaceBrush(isLight, settings.GlassBlur);
    }

    /// <summary>
    /// Ultra-sheer glass sheen placed on top of LiveGlassBackdrop (pure glass reflection, never solid).
    /// </summary>
    public static Brush GlassSurfaceBrush(bool isLight, double glassBlur = 0.0)
    {
        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops = isLight
                ?
                [
                    new GradientStop(Color.FromArgb(0x47, 0xFF, 0xFF, 0xFF), 0.0),
                    new GradientStop(Color.FromArgb(0x38, 0xF2, 0xF4, 0xFA), 0.55),
                    new GradientStop(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), 1.0)
                ]
                :
                [
                    new GradientStop(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), 0.0),
                    new GradientStop(Color.FromArgb(0x1C, 0x10, 0x10, 0x16), 0.5),
                    new GradientStop(Color.FromArgb(0x24, 0x18, 0x18, 0x22), 1.0)
                ]
        };
    }

    public static LinearGradientBrush GlassRimBrush(bool isLight) => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(1, 1),
        GradientStops = isLight
            ?
            [
                new GradientStop(Color.FromArgb(0x36, 0x11, 0x11, 0x16), 0.0),
                new GradientStop(Color.FromArgb(0x1C, 0x11, 0x11, 0x16), 0.5),
                new GradientStop(Color.FromArgb(0x2E, 0x11, 0x11, 0x16), 1.0)
            ]
            :
            [
                new GradientStop(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF), 0.0),
                new GradientStop(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 0.5),
                new GradientStop(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF), 1.0)
            ]
    };

    public static LinearGradientBrush GlassCardRim(bool isLight) => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(1, 1),
        GradientStops = isLight
            ?
            [
                new GradientStop(Color.FromArgb(0x28, 0x11, 0x11, 0x16), 0.0),
                new GradientStop(Color.FromArgb(0x14, 0x11, 0x11, 0x16), 0.55),
                new GradientStop(Color.FromArgb(0x22, 0x11, 0x11, 0x16), 1.0)
            ]
            :
            [
                new GradientStop(Color.FromArgb(0x3B, 0xFF, 0xFF, 0xFF), 0.0),
                new GradientStop(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF), 0.55),
                new GradientStop(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), 1.0)
            ]
    };

    public static SolidColorBrush TextPrimary(bool isLight) =>
        new(isLight ? Color.FromArgb(0xF5, 0x11, 0x11, 0x16) : Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush TextSecondary(bool isLight) =>
        new(isLight ? Color.FromArgb(0xB3, 0x11, 0x11, 0x16) : Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush TextMuted(bool isLight) =>
        new(isLight ? Color.FromArgb(0x80, 0x11, 0x11, 0x16) : Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush SurfaceRow(bool isLight) =>
        new(isLight ? Color.FromArgb(0x0D, 0x11, 0x11, 0x16) : Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush SurfaceHover(bool isLight) =>
        new(isLight ? Color.FromArgb(0x1C, 0x11, 0x11, 0x16) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush ScrollThumb(bool isLight) =>
        new(isLight ? Color.FromArgb(0x3D, 0x11, 0x11, 0x16) : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush ScrollThumbHover(bool isLight) =>
        new(isLight ? Color.FromArgb(0x6E, 0x11, 0x11, 0x16) : Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush SliderTrack(bool isLight) =>
        new(isLight ? Color.FromArgb(0x2E, 0x11, 0x11, 0x16) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush AccentFill(bool isLight) =>
        new(isLight ? Color.FromArgb(0xEB, 0x11, 0x11, 0x16) : Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush AccentText(bool isLight) =>
        new(isLight ? Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xF5, 0x11, 0x11, 0x16));

    public static Grid BuildHeader(string title, Action onBack, Action onClose, Action<MouseButtonEventArgs> onDrag, bool isLight = false)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.MouseLeftButtonDown += (_, e) => onDrag(e);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var backBtn = CreateCircleIconButton(Theme.LucideIcons.ChevronLeft, 13, 13, onBack, isLight);
        backBtn.Margin = new Thickness(0, 0, 8, 0);
        left.Children.Add(backBtn);

        left.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = TextPrimary(isLight),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var closeBtn = CreateCircleIconButton(Theme.LucideIcons.CloseX, 12, 12, onClose, isLight);
        Grid.SetColumn(closeBtn, 1);
        grid.Children.Add(closeBtn);

        return grid;
    }

    public static Border CreateCircleIconButton(string pathData, double iconW, double iconH, Action onClick, bool isLight = false)
    {
        var idle = SurfaceRow(isLight);
        var hover = SurfaceHover(isLight);

        var btn = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = idle,
            BorderBrush = GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };

        btn.Child = Theme.LucideIcons.Create(pathData, Math.Max(iconW, iconH), TextPrimary(isLight), 2.0);

        btn.MouseEnter += (_, _) => btn.Background = hover;
        btn.MouseLeave += (_, _) => btn.Background = idle;
        btn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        btn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };

        return btn;
    }

    public static Border CreatePillButton(string text, bool isPrimary, Action onClick, bool isLight = false)
    {
        var idle = isPrimary ? AccentFill(isLight) : SurfaceRow(isLight);
        var hover = isPrimary
            ? new SolidColorBrush(isLight ? Color.FromRgb(0x22, 0x22, 0x2A) : Colors.White)
            : SurfaceHover(isLight);
        var fg = isPrimary ? AccentText(isLight) : TextPrimary(isLight);

        var btn = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 6, 12, 6),
            Background = idle,
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = text,
                Foreground = fg,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };

        btn.MouseEnter += (_, _) => btn.Background = hover;
        btn.MouseLeave += (_, _) => btn.Background = idle;
        btn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        btn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };

        return btn;
    }

    /// <summary>
    /// Unified segmented subtab control with smooth sliding pill indicator across Settings and Ability modals.
    /// </summary>
    public static Border CreateSegmentedControl(string[] options, string active, Action<string> onSelect, bool isLight = false)
    {
        var track = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(3),
            Background = new SolidColorBrush(isLight
                ? Color.FromArgb(0x18, 0x11, 0x11, 0x16)
                : Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
            BorderBrush = GlassCardRim(isLight),
            BorderThickness = new Thickness(1)
        };

        var host = new Grid();
        var pillTranslate = new TranslateTransform(0, 0);
        var activePill = new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = AccentFill(isLight),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
            RenderTransform = pillTranslate
        };
        host.Children.Add(activePill);

        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var hoverBrush = SurfaceHover(isLight);
        var segs = new List<(Border Seg, TextBlock Label, string Opt)>();
        int activeIdx = Math.Max(0, Array.IndexOf(options, active));
        bool animating = false;

        void SnapPillTo(int idx)
        {
            if (idx < 0 || idx >= segs.Count) return;
            var targetSeg = segs[idx].Seg;
            if (targetSeg.ActualWidth <= 0) return;
            var pt = targetSeg.TranslatePoint(new Point(0, 0), panel);
            activePill.Width = targetSeg.ActualWidth;
            pillTranslate.X = pt.X;
        }

        for (int i = 0; i < options.Length; i++)
        {
            string opt = options[i];
            int idx = i;
            bool isActive = idx == activeIdx;
            var lbl = new TextBlock
            {
                Text = opt,
                Foreground = isActive ? AccentText(isLight) : TextSecondary(isLight),
                FontSize = 11,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var seg = new Border
            {
                CornerRadius = new CornerRadius(7),
                Margin = new Thickness(i > 0 ? 3 : 0, 0, 0, 0),
                Padding = new Thickness(10, 5, 10, 5),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = lbl
            };

            seg.MouseEnter += (_, _) =>
            {
                if (idx != activeIdx) seg.Background = hoverBrush;
            };
            seg.MouseLeave += (_, _) => seg.Background = Brushes.Transparent;

            seg.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (animating || idx == activeIdx) return;

                activeIdx = idx;
                for (int j = 0; j < segs.Count; j++)
                {
                    bool sel = j == activeIdx;
                    segs[j].Seg.Background = Brushes.Transparent;
                    segs[j].Label.Foreground = sel ? AccentText(isLight) : TextSecondary(isLight);
                    segs[j].Label.FontWeight = sel ? FontWeights.SemiBold : FontWeights.Medium;
                }

                if (seg.ActualWidth > 0 && activePill.ActualWidth > 0)
                {
                    animating = true;
                    var dest = seg.TranslatePoint(new Point(0, 0), panel);
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    var dur = TimeSpan.FromMilliseconds(155);

                    var xAnim = new DoubleAnimation(pillTranslate.X, dest.X, dur) { EasingFunction = ease };
                    var wAnim = new DoubleAnimation(activePill.ActualWidth, seg.ActualWidth, dur) { EasingFunction = ease };
                    xAnim.Completed += (_, _) =>
                    {
                        animating = false;
                        onSelect(opt);
                    };

                    pillTranslate.BeginAnimation(TranslateTransform.XProperty, xAnim);
                    activePill.BeginAnimation(FrameworkElement.WidthProperty, wAnim);
                }
                else
                {
                    onSelect(opt);
                }
            };

            segs.Add((seg, lbl, opt));
            panel.Children.Add(seg);
        }

        panel.Loaded += (_, _) => SnapPillTo(activeIdx);
        panel.SizeChanged += (_, _) => { if (!animating) SnapPillTo(activeIdx); };

        host.Children.Add(panel);
        track.Child = host;
        return track;
    }

    public static Border CreatePillDivider(bool isLight) => new()
    {
        Width = 1,
        Height = 20,
        Margin = new Thickness(7, 0, 7, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(isLight
            ? Color.FromArgb(0x22, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))
    };

    public static Border CreatePillIconButton(
        string lucidePath, string tooltip, bool isActive, Action onClick, bool isLight, double iconSize = 15)
    {
        var idle = isActive ? AccentFill(isLight) : SurfaceRow(isLight);
        var hover = isActive ? AccentFill(isLight) : SurfaceHover(isLight);
        var fg = isActive ? AccentText(isLight) : TextPrimary(isLight);

        var btn = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = idle,
            BorderBrush = isActive ? Brushes.Transparent : GlassCardRim(isLight),
            BorderThickness = new Thickness(isActive ? 0 : 1),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            Child = Theme.LucideIcons.Create(lucidePath, iconSize, fg, 1.9)
        };

        btn.MouseEnter += (_, _) => btn.Background = hover;
        btn.MouseLeave += (_, _) => btn.Background = idle;
        btn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        btn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return btn;
    }

    public static Border CreatePillSelectorChip(string text, Action onClick, bool isLight, string? tooltip = null)
    {
        var idle = SurfaceRow(isLight);
        var hover = SurfaceHover(isLight);
        var fg = TextPrimary(isLight);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        row.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = fg,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0)
        });
        row.Children.Add(Theme.LucideIcons.Create(Theme.LucideIcons.ChevronDown, 11, TextSecondary(isLight), 2.1));

        var chip = new Border
        {
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10, 0, 8, 0),
            Background = idle,
            BorderBrush = GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = tooltip,
            Child = row
        };

        chip.MouseEnter += (_, _) => chip.Background = hover;
        chip.MouseLeave += (_, _) => chip.Background = idle;
        chip.MouseLeftButtonDown += (_, e) => e.Handled = true;
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return chip;
    }
}
