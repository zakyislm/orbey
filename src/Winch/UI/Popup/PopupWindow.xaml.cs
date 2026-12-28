using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Winch.Core.Features;
using Winch.Core.Settings;
using Winch.Core.Win32;

namespace Winch.UI.Popup;

public partial class PopupWindow : Window
{
    private readonly FeatureRegistry _registry;
    private readonly SettingsService _settingsService;
    private readonly LiveGlassBackdrop _glassBackdrop;
    private readonly List<(Border Tile, IFeatureModule Feature)> _tileEntries = [];

    private Window? _lastAnchor;

    public PopupWindow(FeatureRegistry registry, SettingsService settingsService)
    {
        InitializeComponent();
        LiquidGlassHelper.AttachGlassChrome(this);
        Theme.KeyboardNavHelper.AttachWindow(this);
        _registry = registry;
        _settingsService = settingsService;

        _glassBackdrop = new LiveGlassBackdrop(this, cornerRadius: 24);
        _glassBackdrop.BackdropBrightnessChanged += _ =>
        {
            if (IsVisible) ApplyTheme();
        };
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

        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;

        if (e.Key == Key.Escape)
        {
            HideSmooth();
            e.Handled = true;
            return;
        }

        if (_tileEntries.Count == 0) return;

        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            int numIdx = e.Key switch
            {
                >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
                >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
                _ => -1
            };
            if (numIdx >= 0 && numIdx < _tileEntries.Count)
            {
                e.Handled = true;
                OpenFeature(_tileEntries[numIdx].Feature);
                return;
            }
        }

        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)) return;

        int count = _tileEntries.Count;
        int cols = Math.Max(1, TilesGrid.Columns);
        int cur = _tileEntries.FindIndex(t => t.Tile.IsKeyboardFocused);

        int next;
        if (e.Key == Key.Home)
        {
            next = 0;
        }
        else if (e.Key == Key.End)
        {
            next = count - 1;
        }
        else if (cur < 0)
        {
            next = e.Key is Key.Left or Key.Up ? count - 1 : 0;
        }
        else
        {
            next = e.Key switch
            {
                Key.Right => (cur + 1) % count,
                Key.Left => (cur - 1 + count) % count,
                Key.Down => cur + cols < count ? cur + cols : cur % cols,
                Key.Up => cur - cols >= 0 ? cur - cols : ComputeLastRowIndex(cur % cols, cols, count),
                _ => cur
            };
        }

        Theme.KeyboardNavHelper.FocusByKeyboard(_tileEntries[next].Tile);
        e.Handled = true;
    }

    private static int ComputeLastRowIndex(int col, int cols, int count)
    {
        int rows = (count + cols - 1) / cols;
        int candidate = ((rows - 1) * cols) + col;
        return candidate < count ? candidate : Math.Max(0, candidate - cols);
    }

    private async void OpenFeature(IFeatureModule feature)
    {
        HideSmooth();
        await Task.Delay(32);
        feature.Open();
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

        if (TilesGrid.Children.Count == 0) RebuildTiles();
        RootLayer.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        WindowPositionHelper.PlaceNearAnchor(this, orb);

        double capW = ActualWidth > 0 ? ActualWidth : RootLayer.DesiredSize.Width;
        double capH = ActualHeight > 0 ? ActualHeight : RootLayer.DesiredSize.Height;
        if (isGlass && !IsVisible && capW > 1 && capH > 1)
        {
            _glassBackdrop.CaptureRegion(Left, Top, capW, capH, orb);
        }

        ApplyTheme();

        bool wasVisible = IsVisible && Equals(Tag, "open");
        if (!wasVisible)
        {
            Theme.MotionHelper.PrepareModalPopIn(this, RootLayer);
        }
        Show();
        WindowPositionHelper.PlaceNearAnchor(this, orb);
        if (!wasVisible)
        {
            Theme.MotionHelper.PlayModalPopIn(this, RootLayer);
        }
        Activate();
    }

    public long LastClosedTick { get; private set; }
    public bool IsEffectivelyOpen => IsVisible && Equals(Tag, "open");

    public void HideSmooth()
    {
        LastClosedTick = Environment.TickCount64;
        Theme.MotionHelper.HideSmooth(this, RootLayer);
    }

    private void RebuildTiles()
    {
        TilesGrid.Children.Clear();
        _tileEntries.Clear();
        var enabled = _registry.Enabled.ToList();
        TilesGrid.Columns = Math.Min(3, Math.Max(1, enabled.Count));

        foreach (var feature in enabled)
        {
            var tile = CreateTile(feature);
            _tileEntries.Add((tile, feature));
            TilesGrid.Children.Add(tile);
        }
    }

    private Border CreateTile(IFeatureModule feature)
    {
        bool isLight = ThemeHelper.ResolveIsLight(_settingsService.Current, _glassBackdrop.IsBrightBackdrop);
        var idleBrush = Modals.ModalChromeBuilder.SurfaceRow(isLight);
        var hoverBrush = Modals.ModalChromeBuilder.SurfaceHover(isLight);
        var activeBrush = Modals.ModalChromeBuilder.AccentFill(isLight);
        var activeFg = Modals.ModalChromeBuilder.AccentText(isLight);
        var normalFg = Modals.ModalChromeBuilder.TextPrimary(isLight);
        var initialFg = feature.IsActive ? activeFg : normalFg;

        var tile = new Border
        {
            Width = 80,
            Height = 80,
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(16),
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

        var icon = Theme.LucideIcons.Create(feature.IconGeometry, 20, initialFg, 1.85);
        var iconPath = (Path)((Canvas)icon.Child).Children[0];

        var label = new TextBlock
        {
            Text = feature.DisplayName,
            Foreground = initialFg,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        stack.Children.Add(icon);
        stack.Children.Add(label);
        tile.Child = stack;

        void ApplyVisual(bool hovered)
        {
            bool act = feature.IsActive;
            tile.Background = act ? activeBrush : (hovered ? hoverBrush : idleBrush);
            var fg = act ? activeFg : normalFg;
            label.Foreground = fg;
            iconPath.Stroke = fg;
        }

        tile.MouseEnter += (_, _) => ApplyVisual(hovered: true);
        tile.MouseLeave += (_, _) => ApplyVisual(hovered: false);
        tile.MouseLeftButtonUp += (_, _) => OpenFeature(feature);

        Theme.KeyboardNavHelper.MakeInteractive(
            tile,
            () => OpenFeature(feature),
            isLight,
            accessibleName: feature.DisplayName,
            cornerRadius: 16,
            outset: 1.5);

        return tile;
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (IsEffectivelyOpen) HideSmooth();
    }
}
