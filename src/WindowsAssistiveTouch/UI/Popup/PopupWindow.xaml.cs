using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WindowsAssistiveTouch.Core.Features;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;

namespace WindowsAssistiveTouch.UI.Popup;

public partial class PopupWindow : Window
{
    private readonly FeatureRegistry _registry;
    private readonly SettingsService _settingsService;
    private readonly LiveGlassBackdrop _glassBackdrop;

    private Window? _lastAnchor;

    public PopupWindow(FeatureRegistry registry, SettingsService settingsService)
    {
        InitializeComponent();
        LiquidGlassHelper.AttachGlassChrome(this);
        _registry = registry;
        _settingsService = settingsService;

        _glassBackdrop = new LiveGlassBackdrop(this, cornerRadius: 16);
        RootLayer.Children.Insert(0, _glassBackdrop.Host);

        SourceInitialized += (_, _) =>
        {
            LiquidGlassHelper.ConfigureOverlayWindow(this, noActivate: false);
            ApplyTheme();
        };

        SizeChanged += (_, _) =>
        {
            if (IsVisible && _lastAnchor is not null)
            {
                WindowPositionHelper.PlaceNearAnchor(this, _lastAnchor);
            }
        };
    }

    public void ApplyTheme()
    {
        var s = _settingsService.Current;
        bool isGlass = !string.Equals(s.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);
        _glassBackdrop.IsEnabled = isGlass;
        if (isGlass)
        {
            _glassBackdrop.SetBlur(s.GlassBlur);
        }

        bool isLight = ThemeHelper.ResolveIsLight(s, _glassBackdrop.IsBrightBackdrop);
        GlassShell.Background = Modals.ModalChromeBuilder.ResolveShellSurface(s, isLight);
        GlassShell.BorderBrush = Modals.ModalChromeBuilder.GlassRimBrush(isLight);
        RebuildTiles();
    }

    public void ShowNearOrb(Window orb)
    {
        _lastAnchor = orb;
        var s = _settingsService.Current;
        bool isGlass = !string.Equals(s.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);
        _glassBackdrop.IsEnabled = isGlass;
        if (isGlass)
        {
            _glassBackdrop.SetBlur(s.GlassBlur);
        }

        RebuildTiles();
        RootLayer.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        WindowPositionHelper.PlaceNearAnchor(this, orb);

        double capW = ActualWidth > 0 ? ActualWidth : RootLayer.DesiredSize.Width;
        double capH = ActualHeight > 0 ? ActualHeight : RootLayer.DesiredSize.Height;
        if (isGlass && !IsVisible && capW > 1 && capH > 1)
        {
            _glassBackdrop.CaptureRegion(Left, Top, capW, capH, orb);
        }

        ApplyTheme();
        Show();
        WindowPositionHelper.PlaceNearAnchor(this, orb);
        Activate();
    }

    private void RebuildTiles()
    {
        TilesGrid.Children.Clear();
        var enabled = _registry.Enabled.ToList();
        TilesGrid.Columns = Math.Min(3, Math.Max(1, enabled.Count));

        foreach (var feature in enabled)
        {
            TilesGrid.Children.Add(CreateTile(feature));
        }
    }

    private UIElement CreateTile(IFeatureModule feature)
    {
        bool isLight = ThemeHelper.ResolveIsLight(_settingsService.Current, _glassBackdrop.IsBrightBackdrop);
        var idleBrush = Modals.ModalChromeBuilder.SurfaceRow(isLight);
        var hoverBrush = Modals.ModalChromeBuilder.SurfaceHover(isLight);
        var activeBrush = Modals.ModalChromeBuilder.AccentFill(isLight);
        var textBrush = feature.IsActive
            ? Modals.ModalChromeBuilder.AccentText(isLight)
            : Modals.ModalChromeBuilder.TextPrimary(isLight);

        var tile = new Border
        {
            Width = 80,
            Height = 80,
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(12),
            Background = feature.IsActive ? activeBrush : idleBrush,
            BorderBrush = Modals.ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var icon = Theme.LucideIcons.Create(feature.IconGeometry, 20, textBrush, 1.85);

        var label = new TextBlock
        {
            Text = feature.DisplayName,
            Foreground = textBrush,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        stack.Children.Add(icon);
        stack.Children.Add(label);
        tile.Child = stack;

        tile.MouseEnter += (_, _) => tile.Background = feature.IsActive ? activeBrush : hoverBrush;
        tile.MouseLeave += (_, _) => tile.Background = feature.IsActive ? activeBrush : idleBrush;
        tile.MouseLeftButtonUp += (_, _) =>
        {
            Hide();
            feature.Open();
        };

        return tile;
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (IsVisible) Hide();
    }
}
