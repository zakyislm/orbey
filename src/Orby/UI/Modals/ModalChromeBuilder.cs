using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Orby.UI.Modals;

public sealed record GlassMenuItem(
    string Label,
    string IconGeometry,
    Action OnClick,
    bool IsDestructive = false,
    bool IsAccentIcon = false,
    bool SeparatorBefore = false);

public static class ModalChromeBuilder
{
    public static readonly Color SelectionBlue = Color.FromRgb(0x3B, 0x82, 0xF6);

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
        new(isLight ? Color.FromArgb(0x9E, 0x11, 0x11, 0x16) : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush SurfaceRow(bool isLight) =>
        new(isLight ? Color.FromArgb(0x0D, 0x11, 0x11, 0x16) : Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush SurfaceHover(bool isLight) =>
        new(isLight ? Color.FromArgb(0x1C, 0x11, 0x11, 0x16) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush SelectedRowSurface(bool isLight) =>
        new(isLight ? Color.FromArgb(0x22, 0x25, 0x63, 0xEB) : Color.FromArgb(0x26, 0x3B, 0x82, 0xF6));

    public static SolidColorBrush SelectedRowBorder(bool isLight) =>
        new(isLight ? Color.FromArgb(0x66, 0x25, 0x63, 0xEB) : Color.FromArgb(0x6B, 0x60, 0xA5, 0xFA));

    public static SolidColorBrush DestructiveSurface(bool isLight) =>
        new(isLight ? Color.FromArgb(0x1F, 0xDC, 0x26, 0x26) : Color.FromArgb(0x24, 0xF8, 0x71, 0x71));

    public static SolidColorBrush DestructiveHover(bool isLight) =>
        new(isLight ? Color.FromArgb(0x33, 0xDC, 0x26, 0x26) : Color.FromArgb(0x38, 0xF8, 0x71, 0x71));

    public static SolidColorBrush DestructiveBorder(bool isLight) =>
        new(isLight ? Color.FromArgb(0x47, 0xDC, 0x26, 0x26) : Color.FromArgb(0x47, 0xF8, 0x71, 0x71));

    public static SolidColorBrush DestructiveText(bool isLight) =>
        new(isLight ? Color.FromArgb(0xF5, 0xB9, 0x1C, 0x1C) : Color.FromArgb(0xF2, 0xF8, 0x71, 0x71));

    public static SolidColorBrush ScrollThumb(bool isLight) =>
        new(isLight ? Color.FromArgb(0x3D, 0x11, 0x11, 0x16) : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush ScrollThumbHover(bool isLight) =>
        new(isLight ? Color.FromArgb(0x6E, 0x11, 0x11, 0x16) : Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush SliderTrack(bool isLight) =>
        new(isLight ? Color.FromArgb(0x2E, 0x11, 0x11, 0x16) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush AccentFill(bool isLight) =>
        new(isLight ? Color.FromArgb(0xF0, 0x11, 0x11, 0x16) : Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush AccentText(bool isLight) =>
        new(isLight ? Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xF5, 0x11, 0x11, 0x16));

    public static Border CreateTopGrabber(bool isLight) => new()
    {
        Width = 34,
        Height = 4,
        CornerRadius = new CornerRadius(2),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 0, 0, 5),
        IsHitTestVisible = false,
        Background = new SolidColorBrush(isLight
            ? Color.FromArgb(0x36, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF))
    };

    /// <summary>
    /// Continuous smooth rotating arc spinner (indeterminate motion) for download/loading states.
    /// </summary>
    public static Grid CreateSpinner(double size, Brush strokeBrush, double strokeThickness = 1.9)
    {
        double half = size / 2.0;
        double r = Math.Max(2.0, half - (strokeThickness / 2.0) - 0.5);

        // Faint circular track behind spinning arc
        var track = new Ellipse
        {
            Width = r * 2,
            Height = r * 2,
            Stroke = strokeBrush,
            Opacity = 0.22,
            StrokeThickness = strokeThickness,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        // 240-degree round-cap arc starting at 12 o'clock
        var startPt = new Point(half, half - r);
        double endRad = (240.0 - 90.0) * Math.PI / 180.0;
        var endPt = new Point(half + (r * Math.Cos(endRad)), half + (r * Math.Sin(endRad)));

        var fig = new PathFigure { StartPoint = startPt, IsClosed = false };
        fig.Segments.Add(new ArcSegment(endPt, new Size(r, r), 0, isLargeArc: true, SweepDirection.Clockwise, isStroked: true));

        var rot = new RotateTransform(0, half, half);
        var arc = new Path
        {
            Width = size,
            Height = size,
            Stroke = strokeBrush,
            StrokeThickness = strokeThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = new PathGeometry([fig]),
            RenderTransform = rot
        };

        var spinAnim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(820))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        rot.BeginAnimation(RotateTransform.AngleProperty, spinAnim);

        var host = new Grid
        {
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false
        };
        host.Children.Add(track);
        host.Children.Add(arc);
        return host;
    }

    /// <summary>
    /// Pill button showing a continuous spinning indicator while downloading;
    /// switches to a destructive "Cancel" state on hover or keyboard focus without width jitter.
    /// </summary>
    public static Border CreateDownloadingCancelPill(
        bool isLight,
        Action onCancel,
        out TextBlock idleLabelTb,
        double height = 30,
        string idleLabel = "Downloading",
        double fixedWidth = 114)
    {
        var idleBg = SurfaceRow(isLight);
        var idleBorder = GlassCardRim(isLight);
        var cancelBg = DestructiveHover(isLight);
        var cancelBorder = DestructiveBorder(isLight);

        var idleSlide = new TranslateTransform(0, 0);
        var idleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = idleSlide,
            Opacity = 1.0
        };
        var spinner = CreateSpinner(12, TextPrimary(isLight), 1.85);
        spinner.Margin = new Thickness(0, 0, 6, 0);
        idleRow.Children.Add(spinner);

        idleLabelTb = new TextBlock
        {
            Text = idleLabel,
            Foreground = TextPrimary(isLight),
            FontSize = height <= 28 ? 11 : 11.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };
        idleRow.Children.Add(idleLabelTb);

        var cancelSlide = new TranslateTransform(0, 7);
        var cancelTb = new TextBlock
        {
            Text = "Cancel",
            Foreground = DestructiveText(isLight),
            FontSize = height <= 28 ? 11 : 11.5,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = cancelSlide,
            Opacity = 0.0,
            IsHitTestVisible = false
        };

        var cancelBgOverlay = new Border
        {
            CornerRadius = new CornerRadius(Math.Max(0, (height / 2.0) - 1)),
            Background = cancelBg,
            Opacity = 0.0,
            IsHitTestVisible = false
        };

        var textViewport = new Grid
        {
            ClipToBounds = true,
            Margin = new Thickness(10, 0, 10, 0)
        };
        textViewport.Children.Add(idleRow);
        textViewport.Children.Add(cancelTb);

        var pillLayer = new Grid();
        pillLayer.Children.Add(cancelBgOverlay);
        pillLayer.Children.Add(textViewport);

        var btn = new Border
        {
            Width = fixedWidth,
            Height = height,
            CornerRadius = new CornerRadius(height / 2.0),
            Background = idleBg,
            BorderBrush = idleBorder,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Cancel download",
            Child = pillLayer
        };

        bool showingCancel = false;
        void SetCancelVisual(bool showCancel)
        {
            if (showingCancel == showCancel) return;
            showingCancel = showCancel;

            var slideEase = new QuarticEase { EasingMode = EasingMode.EaseOut };
            var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            var durIn = TimeSpan.FromMilliseconds(165);
            var durOut = TimeSpan.FromMilliseconds(135);

            btn.BorderBrush = showCancel ? cancelBorder : idleBorder;
            cancelBgOverlay.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(showCancel ? 1.0 : 0.0, TimeSpan.FromMilliseconds(155)) { EasingFunction = fadeEase });

            idleSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(showCancel ? -7.0 : 0.0, showCancel ? durOut : durIn) { EasingFunction = slideEase });
            idleRow.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(showCancel ? 0.0 : 1.0, showCancel ? durOut : durIn) { EasingFunction = fadeEase });

            cancelSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(showCancel ? 0.0 : 7.0, showCancel ? durIn : durOut) { EasingFunction = slideEase });
            cancelTb.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(showCancel ? 1.0 : 0.0, showCancel ? durIn : durOut) { EasingFunction = fadeEase });
        }

        btn.MouseEnter += (_, _) => SetCancelVisual(true);
        btn.MouseLeave += (_, _) => SetCancelVisual(btn.IsKeyboardFocused && Theme.KeyboardNavHelper.IsKeyboardMode);
        btn.GotKeyboardFocus += (_, _) => { if (Theme.KeyboardNavHelper.IsKeyboardMode) SetCancelVisual(true); };
        btn.LostKeyboardFocus += (_, _) => SetCancelVisual(btn.IsMouseOver);
        btn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        btn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onCancel();
        };

        Theme.KeyboardNavHelper.MakeInteractive(btn, onCancel, isLight, accessibleName: "Cancel download", cornerRadius: height / 2.0);
        return btn;
    }

    public static Grid BuildHeader(
        string title, Action onBack, Action onClose, Action<MouseButtonEventArgs> onDrag,
        bool isLight = false, bool showGrabber = false, UIElement? rightExtras = null,
        bool showBack = true, double titleFontSize = 13.5)
    {
        var outer = new Grid
        {
            Margin = new Thickness(0, 0, 0, 10),
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll
        };
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.MouseLeftButtonDown += (_, e) => onDrag(e);

        if (showGrabber)
        {
            var grabber = CreateTopGrabber(isLight);
            Grid.SetRow(grabber, 0);
            outer.Children.Add(grabber);
        }

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        if (showBack)
        {
            var backBtn = CreateCircleIconButton(Theme.LucideIcons.ChevronLeft, 13, 13, onBack, isLight, tooltip: "Back");
            backBtn.Margin = new Thickness(0, 0, 8, 0);
            left.Children.Add(backBtn);
        }

        if (!string.IsNullOrEmpty(title))
        {
            left.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = TextPrimary(isLight),
                FontSize = titleFontSize,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        Grid.SetColumn(left, 0);
        row.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (rightExtras is not null)
        {
            right.Children.Add(rightExtras);
        }
        var closeBtn = CreateCircleIconButton(Theme.LucideIcons.CloseX, 12, 12, onClose, isLight, tooltip: "Close");
        right.Children.Add(closeBtn);

        Grid.SetColumn(right, 1);
        row.Children.Add(right);

        Grid.SetRow(row, 1);
        outer.Children.Add(row);

        return outer;
    }

    public static Border CreateCircleIconButton(
        string pathData, double iconW, double iconH, Action onClick,
        bool isLight = false, double size = 26, string? tooltip = null)
    {
        var idle = SurfaceRow(isLight);
        var hover = SurfaceHover(isLight);

        var btn = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2.0),
            Background = idle,
            BorderBrush = GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = tooltip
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

        Theme.KeyboardNavHelper.MakeInteractive(btn, onClick, isLight, accessibleName: tooltip);
        return btn;
    }

    public static Border CreateMoreDotsButton(Action<Border> onClick, bool isLight, double size = 24)
    {
        var idle = SurfaceRow(isLight);
        var hover = SurfaceHover(isLight);
        var dotFill = TextSecondary(isLight);

        var dots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        for (int i = 0; i < 3; i++)
        {
            dots.Children.Add(new Ellipse
            {
                Width = 2.6,
                Height = 2.6,
                Fill = dotFill,
                Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0)
            });
        }

        var btn = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2.0),
            Background = idle,
            BorderBrush = GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = "Actions",
            Child = dots
        };

        btn.MouseEnter += (_, _) => btn.Background = hover;
        btn.MouseLeave += (_, _) => btn.Background = idle;
        btn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        btn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick(btn);
        };
        Theme.KeyboardNavHelper.MakeInteractive(btn, () => onClick(btn), isLight, accessibleName: "Actions");
        return btn;
    }

    public static Border CreateCheckCircle(bool isSelected, bool isLight, double size = 20)
    {
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2.0),
            Background = isSelected ? new SolidColorBrush(SelectionBlue) : Brushes.Transparent,
            BorderBrush = isSelected
                ? new SolidColorBrush(SelectionBlue)
                : new SolidColorBrush(isLight ? Color.FromArgb(0x52, 0x11, 0x11, 0x16) : Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1.3),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        if (isSelected)
        {
            border.Child = Theme.LucideIcons.Create(Theme.LucideIcons.Check, 11, Brushes.White, 2.5);
        }
        return border;
    }

    public static Border CreatePillButton(
        string text, bool isPrimary, Action onClick, bool isLight = false,
        bool isDestructive = false, double height = 28)
    {
        Brush idle;
        Brush hover;
        Brush fg;
        Brush border;
        Thickness borderThick;
        FontWeight weight;

        if (isPrimary)
        {
            idle = AccentFill(isLight);
            hover = new SolidColorBrush(isLight ? Color.FromRgb(0x22, 0x22, 0x2A) : Colors.White);
            fg = AccentText(isLight);
            border = Brushes.Transparent;
            borderThick = new Thickness(0);
            weight = FontWeights.SemiBold;
        }
        else if (isDestructive)
        {
            idle = DestructiveSurface(isLight);
            hover = DestructiveHover(isLight);
            fg = DestructiveText(isLight);
            border = DestructiveBorder(isLight);
            borderThick = new Thickness(1);
            weight = FontWeights.Medium;
        }
        else
        {
            idle = SurfaceRow(isLight);
            hover = SurfaceHover(isLight);
            fg = TextPrimary(isLight);
            border = GlassCardRim(isLight);
            borderThick = new Thickness(1);
            weight = FontWeights.Medium;
        }

        var btn = new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(height / 2.0),
            Padding = new Thickness(12, 0, 12, 0),
            Background = idle,
            BorderBrush = border,
            BorderThickness = borderThick,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                Foreground = fg,
                FontSize = height <= 25 ? 10.5 : 11,
                FontWeight = weight,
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

        Theme.KeyboardNavHelper.MakeInteractive(btn, onClick, isLight, accessibleName: text);
        return btn;
    }

    /// <summary>
    /// Opens a sleek Orby Liquid Glass contextual action menu anchored to a trigger button.
    /// </summary>
    public static System.Windows.Controls.Primitives.Popup ShowGlassContextMenu(UIElement placementTarget, IReadOnlyList<GlassMenuItem> items, bool isLight)
    {
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = placementTarget,
            Placement = PlacementMode.Bottom,
            VerticalOffset = 6,
            HorizontalOffset = -124,
            AllowsTransparency = true,
            StaysOpen = false,
            PopupAnimation = PopupAnimation.Fade
        };

        var stack = new StackPanel();
        var menuRows = new List<(Border Row, Action OnSelect)>();
        var hoverBrush = SurfaceHover(isLight);
        var divBrush = new SolidColorBrush(isLight
            ? Color.FromArgb(0x1C, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));

        foreach (var item in items)
        {
            if (item.SeparatorBefore)
            {
                stack.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(6, 4, 6, 4),
                    Background = divBrush
                });
            }

            var row = new Border
            {
                Height = 28,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 0, 10, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };

            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Brush iconFg = item.IsDestructive
                ? DestructiveText(isLight)
                : (item.IsAccentIcon ? new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)) : TextSecondary(isLight));
            Brush textFg = item.IsDestructive ? DestructiveText(isLight) : TextPrimary(isLight);

            var ico = Theme.LucideIcons.Create(item.IconGeometry, 13, iconFg, 1.9);
            ico.Margin = new Thickness(0, 0, 9, 0);
            content.Children.Add(ico);

            content.Children.Add(new TextBlock
            {
                Text = item.Label,
                Foreground = textFg,
                FontSize = 11,
                FontWeight = item.IsDestructive ? FontWeights.Medium : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            });

            row.Child = content;
            var rowHover = item.IsDestructive ? DestructiveSurface(isLight) : hoverBrush;
            row.MouseEnter += (_, _) => row.Background = rowHover;
            row.MouseLeave += (_, _) => { if (!row.IsKeyboardFocused) row.Background = Brushes.Transparent; };
            row.GotKeyboardFocus += (_, _) => { if (Theme.KeyboardNavHelper.IsKeyboardMode) row.Background = rowHover; };
            row.LostKeyboardFocus += (_, _) => { if (!row.IsMouseOver) row.Background = Brushes.Transparent; };
            var captured = item;
            row.MouseLeftButtonDown += (_, e) => e.Handled = true;
            row.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                popup.IsOpen = false;
                captured.OnClick();
            };

            menuRows.Add((row, captured.OnClick));
            stack.Children.Add(row);
        }

        var shell = new Border
        {
            MinWidth = 156,
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(5),
            Margin = new Thickness(8, 4, 8, 12),
            Background = new SolidColorBrush(isLight
                ? Color.FromArgb(0xF5, 0xF7, 0xF8, 0xFB)
                : Color.FromArgb(0xF5, 0x1C, 0x1C, 0x24)),
            BorderBrush = GlassRimBrush(isLight),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 18,
                ShadowDepth = 5,
                Opacity = isLight ? 0.18 : 0.48
            },
            Child = stack
        };

        popup.Child = shell;
        Theme.KeyboardNavHelper.AttachPopupMenuNavigation(popup, shell, menuRows, placementTarget, isLight, initialIndex: 0);
        popup.IsOpen = true;
        return popup;
    }

    /// <summary>
    /// Unified pill segmented control with smooth sliding thumb across Settings and Clipboard.
    /// </summary>
    public static Border CreateSegmentedControl(string[] options, string active, Action<string> onSelect, bool isLight = false, bool stretchEqual = false, bool fireImmediately = false, bool compact = false)
    {
        var track = new Border
        {
            CornerRadius = new CornerRadius(15),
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
            CornerRadius = new CornerRadius(12),
            Background = AccentFill(isLight),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
            RenderTransform = pillTranslate
        };
        host.Children.Add(activePill);

        Panel panel = stretchEqual
            ? new UniformGrid { Rows = 1 }
            : new StackPanel { Orientation = Orientation.Horizontal };
        var hoverBrush = SurfaceHover(isLight);
        var segs = new List<(Border Seg, TextBlock Label, string Opt)>();
        int activeIdx = Math.Max(0, Array.IndexOf(options, active));
        bool animating = false;
        int animSeq = 0;

        void SnapPillTo(int idx)
        {
            if (idx < 0 || idx >= segs.Count) return;
            var targetSeg = segs[idx].Seg;
            if (targetSeg.ActualWidth <= 0) return;
            var pt = targetSeg.TranslatePoint(new Point(0, 0), panel);
            activePill.Width = targetSeg.ActualWidth;
            pillTranslate.X = pt.X;
        }

        void SelectIndex(int idx, bool invokeCallback = true)
        {
            if (idx < 0 || idx >= segs.Count || idx == activeIdx) return;

            var (seg, _, opt) = segs[idx];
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
                int mySeq = ++animSeq;
                animating = true;
                if (invokeCallback && fireImmediately) onSelect(opt);
                var dest = seg.TranslatePoint(new Point(0, 0), panel);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var dur = TimeSpan.FromMilliseconds(165);

                var xAnim = new DoubleAnimation(pillTranslate.X, dest.X, dur) { EasingFunction = ease };
                var wAnim = new DoubleAnimation(activePill.ActualWidth, seg.ActualWidth, dur) { EasingFunction = ease };
                xAnim.Completed += (_, _) =>
                {
                    if (mySeq != animSeq) return;
                    animating = false;
                    if (invokeCallback && !fireImmediately) onSelect(opt);
                };

                pillTranslate.BeginAnimation(TranslateTransform.XProperty, xAnim);
                activePill.BeginAnimation(FrameworkElement.WidthProperty, wAnim);
            }
            else if (invokeCallback)
            {
                onSelect(opt);
            }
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
                FontSize = compact ? 10.5 : 11,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var seg = new Border
            {
                CornerRadius = new CornerRadius(12),
                Margin = stretchEqual ? new Thickness(0) : new Thickness(i > 0 ? (compact ? 2 : 3) : 0, 0, 0, 0),
                Padding = stretchEqual
                    ? new Thickness(4, 5, 4, 5)
                    : (compact ? new Thickness(9, 4, 9, 4) : new Thickness(11, 5, 11, 5)),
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
                SelectIndex(idx);
            };

            segs.Add((seg, lbl, opt));
            panel.Children.Add(seg);
        }

        Theme.KeyboardNavHelper.AttachFocusRing(track, isLight, cornerRadius: 15, accessibleName: string.Join(" / ", options));
        track.KeyDown += (_, e) =>
        {
            if (e.Handled || segs.Count == 0) return;
            if (e.Key == Key.Left)
            {
                e.Handled = true;
                SelectIndex(Math.Max(0, activeIdx - 1));
            }
            else if (e.Key == Key.Right)
            {
                e.Handled = true;
                SelectIndex(Math.Min(segs.Count - 1, activeIdx + 1));
            }
            else if (e.Key == Key.Home)
            {
                e.Handled = true;
                SelectIndex(0);
            }
            else if (e.Key == Key.End)
            {
                e.Handled = true;
                SelectIndex(segs.Count - 1);
            }
            else if (e.Key is Key.Space or Key.Enter)
            {
                e.Handled = true;
                SelectIndex((activeIdx + 1) % segs.Count);
            }
        };

        track.Tag = (Action<string, bool>)((optName, invoke) =>
        {
            int targetIdx = Array.IndexOf(options, optName);
            if (targetIdx >= 0) SelectIndex(targetIdx, invokeCallback: invoke);
        });

        panel.Loaded += (_, _) => SnapPillTo(activeIdx);
        panel.SizeChanged += (_, _) => { if (!animating) SnapPillTo(activeIdx); };

        host.Children.Add(panel);
        track.Child = host;
        return track;
    }

    public static void SyncSegmentedSelection(Border? segmentedControl, string option, bool invokeCallback = false)
    {
        if (segmentedControl?.Tag is Action<string, bool> sync)
        {
            sync(option, invokeCallback);
        }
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
        Theme.KeyboardNavHelper.MakeInteractive(btn, onClick, isLight, accessibleName: tooltip);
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
            Height = 26,
            CornerRadius = new CornerRadius(13),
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
        Theme.KeyboardNavHelper.MakeInteractive(chip, onClick, isLight, accessibleName: tooltip ?? text);
        return chip;
    }

    /// <summary>
    /// Fixed-width selector chip that opens a sleek Liquid Glass dropdown menu with checkmarked active option.
    /// </summary>
    public static Border CreatePillDropdownChip(
        string displayText,
        double fixedWidth,
        IReadOnlyList<(string Value, string Label)> options,
        string activeValue,
        Action<string> onPicked,
        bool isLight,
        string? tooltip = null,
        bool leftAlign = false)
    {
        var idle = SurfaceRow(isLight);
        var hover = SurfaceHover(isLight);

        var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelTb = new TextBlock
        {
            Text = displayText,
            Foreground = TextPrimary(isLight),
            FontSize = 11,
            FontWeight = leftAlign ? FontWeights.Medium : FontWeights.SemiBold,
            HorizontalAlignment = leftAlign ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, leftAlign ? 6 : 3, 0)
        };
        Grid.SetColumn(labelTb, 0);
        grid.Children.Add(labelTb);

        var chev = Theme.LucideIcons.Create(Theme.LucideIcons.ChevronDown, 11, TextSecondary(isLight), 2.1);
        Grid.SetColumn(chev, 1);
        grid.Children.Add(chev);

        var chip = new Border
        {
            Width = fixedWidth,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(leftAlign ? 11 : 9, 0, 9, 0),
            Background = idle,
            BorderBrush = GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = tooltip,
            Child = grid
        };

        System.Windows.Controls.Primitives.Popup? openPopup = null;
        DateTime lastClosedUtc = DateTime.MinValue;

        void ToggleDropdown()
        {
            if (openPopup is { IsOpen: true })
            {
                openPopup.IsOpen = false;
                return;
            }
            if ((DateTime.UtcNow - lastClosedUtc).TotalMilliseconds < 220) return;

            var popup = new System.Windows.Controls.Primitives.Popup
            {
                PlacementTarget = chip,
                Placement = PlacementMode.Bottom,
                VerticalOffset = 6,
                HorizontalOffset = -6,
                AllowsTransparency = true,
                StaysOpen = false,
                PopupAnimation = PopupAnimation.Fade
            };
            popup.Closed += (_, _) => lastClosedUtc = DateTime.UtcNow;

            var stack = new StackPanel();
            var menuRows = new List<(Border Row, Action OnSelect)>();
            int selectedIdx = 0;

            for (int i = 0; i < options.Count; i++)
            {
                var (val, lbl) = options[i];
                bool isSel = string.Equals(val, activeValue, StringComparison.OrdinalIgnoreCase);
                if (isSel) selectedIdx = i;

                var row = new Border
                {
                    Height = 28,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8, 0, 12, 0),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand
                };

                var rowGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                if (isSel)
                {
                    var chk = Theme.LucideIcons.Create(Theme.LucideIcons.Check, 11, TextPrimary(isLight), 2.3);
                    chk.HorizontalAlignment = HorizontalAlignment.Left;
                    Grid.SetColumn(chk, 0);
                    rowGrid.Children.Add(chk);
                }

                var optTb = new TextBlock
                {
                    Text = lbl,
                    Foreground = isSel ? TextPrimary(isLight) : TextSecondary(isLight),
                    FontSize = 11,
                    FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(optTb, 1);
                rowGrid.Children.Add(optTb);

                row.Child = rowGrid;
                row.MouseEnter += (_, _) => row.Background = hover;
                row.MouseLeave += (_, _) => { if (!row.IsKeyboardFocused) row.Background = Brushes.Transparent; };
                row.GotKeyboardFocus += (_, _) => { if (Theme.KeyboardNavHelper.IsKeyboardMode) row.Background = hover; };
                row.LostKeyboardFocus += (_, _) => { if (!row.IsMouseOver) row.Background = Brushes.Transparent; };

                string pickedVal = val;
                void Pick()
                {
                    if (!string.Equals(pickedVal, activeValue, StringComparison.OrdinalIgnoreCase))
                    {
                        onPicked(pickedVal);
                    }
                }
                row.MouseLeftButtonDown += (_, me) => me.Handled = true;
                row.MouseLeftButtonUp += (_, me) =>
                {
                    me.Handled = true;
                    popup.IsOpen = false;
                    Pick();
                };

                menuRows.Add((row, Pick));
                stack.Children.Add(row);
            }

            var popupShell = new Border
            {
                MinWidth = Math.Max(116, fixedWidth),
                MaxWidth = Math.Max(240, fixedWidth + 80),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(5),
                Margin = new Thickness(6, 2, 6, 10),
                Background = new SolidColorBrush(isLight
                    ? Color.FromArgb(0xF5, 0xF7, 0xF8, 0xFB)
                    : Color.FromArgb(0xF5, 0x1C, 0x1C, 0x24)),
                BorderBrush = GlassRimBrush(isLight),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 16,
                    ShadowDepth = 4,
                    Opacity = isLight ? 0.18 : 0.48
                },
                Child = stack
            };

            popup.Child = popupShell;
            Theme.KeyboardNavHelper.AttachPopupMenuNavigation(popup, popupShell, menuRows, chip, isLight, initialIndex: selectedIdx);
            openPopup = popup;
            popup.IsOpen = true;
        }

        chip.MouseEnter += (_, _) => chip.Background = hover;
        chip.MouseLeave += (_, _) => chip.Background = idle;
        chip.MouseLeftButtonDown += (_, e) => e.Handled = true;
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ToggleDropdown();
        };

        chip.Tag = (Action)ToggleDropdown;
        Theme.KeyboardNavHelper.AttachFocusRing(chip, isLight, cornerRadius: 14, accessibleName: tooltip ?? displayText);
        chip.KeyDown += (_, e) =>
        {
            if (e.Handled) return;
            if (e.Key is Key.Enter or Key.Space or Key.Down or Key.Up)
            {
                e.Handled = true;
                ToggleDropdown();
            }
        };

        return chip;
    }
}
