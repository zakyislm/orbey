using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Winch.Core.Settings;
using Winch.UI.Overlays;
using Winch.UI.Theme;

namespace Winch.UI.Modals;

/// <summary>
/// Compact Floating Glass Pill for Zoom lens levels.
/// Layout: [ &lt; ] | [ 1x ] [ 1.5x ] [ 2x ] [ 3x ] | [ x ]
/// </summary>
public sealed class ZoomModalWindow : GlassModalWindow
{
    private static readonly (string Label, double Factor)[] Levels =
    [
        ("1×", 1.0),
        ("1.5×", 1.5),
        ("2×", 2.0),
        ("3×", 3.0)
    ];

    private readonly ZoomLensWindow _lens = new();
    private readonly Border _shell = new();
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<FrameworkElement> _toolbarButtons = [];
    private readonly Dictionary<string, FrameworkElement> _controls = new();
    private string _selected = "1×";
    private string? _pendingFocusKey;

    public ZoomModalWindow(SettingsService settingsService, Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: false, cornerRadius: 24)
    {
        Height = 48;
        SizeToContent = SizeToContent.Width;

        _shell.CornerRadius = new CornerRadius(24);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(8, 0, 8, 0);
        _shell.Cursor = Cursors.SizeAll;
        _shell.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);
        _shell.Child = _bar;
        Content = WrapWithGlassBackdrop(_shell);

        Closed += (_, _) => _lens.Close();
        PreviewKeyDown += OnPreviewKeyDown;
        Rebuild();
    }

    protected override void OnEscapeClose()
    {
        _selected = "1×";
        _lens.StopZoom();
        HandleCloseClick();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;

        if (e.Key == Key.Left)
        {
            if (KeyboardNavHelper.MoveFocusInList(_toolbarButtons, -1, wrap: true)) e.Handled = true;
            return;
        }
        if (e.Key == Key.Right)
        {
            if (KeyboardNavHelper.MoveFocusInList(_toolbarButtons, 1, wrap: true)) e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        int directIdx = e.Key switch
        {
            Key.D1 or Key.NumPad1 => 0,
            Key.D2 or Key.NumPad2 => 1,
            Key.D3 or Key.NumPad3 => 2,
            Key.D4 or Key.NumPad4 => 3,
            _ => -1
        };
        if (directIdx >= 0 && directIdx < Levels.Length)
        {
            SelectZoomLevel(Levels[directIdx].Label, Levels[directIdx].Factor, fromKeyboard: true);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.OemPlus or Key.Add)
        {
            int curIdx = Array.FindIndex(Levels, l => l.Label == _selected);
            int nextIdx = Math.Min(Levels.Length - 1, Math.Max(0, curIdx) + 1);
            SelectZoomLevel(Levels[nextIdx].Label, Levels[nextIdx].Factor, fromKeyboard: true);
            e.Handled = true;
        }
        else if (e.Key is Key.OemMinus or Key.Subtract)
        {
            int curIdx = Array.FindIndex(Levels, l => l.Label == _selected);
            int nextIdx = Math.Max(0, curIdx - 1);
            SelectZoomLevel(Levels[nextIdx].Label, Levels[nextIdx].Factor, fromKeyboard: true);
            e.Handled = true;
        }
    }

    private void SelectZoomLevel(string label, double factor, bool fromKeyboard)
    {
        _selected = label;
        if (fromKeyboard || KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = $"zoom:{label}";
        Rebuild();
        if (factor > 1.0) _lens.StartZoom(factor);
        else _lens.StopZoom();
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

        _bar.Children.Clear();
        _toolbarButtons.Clear();
        _controls.Clear();

        void RegisterControl(string key, FrameworkElement el)
        {
            _toolbarButtons.Add(el);
            _controls[key] = el;
        }

        // Back
        var backBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.ChevronLeft, "Back", false, HandleBackClick, isLight, 15);
        RegisterControl("back", backBtn);
        _bar.Children.Add(backBtn);
        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Zoom level chips
        foreach (var (label, factor) in Levels)
        {
            bool isAct = _selected == label;
            var idle = isAct ? ModalChromeBuilder.AccentFill(isLight) : ModalChromeBuilder.SurfaceRow(isLight);
            var hover = isAct ? ModalChromeBuilder.AccentFill(isLight) : ModalChromeBuilder.SurfaceHover(isLight);
            var fg = isAct ? ModalChromeBuilder.AccentText(isLight) : ModalChromeBuilder.TextPrimary(isLight);

            var chip = new Border
            {
                MinWidth = 42,
                Height = 30,
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(2, 0, 2, 0),
                Background = idle,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = label,
                    Foreground = fg,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            chip.MouseEnter += (_, _) => chip.Background = hover;
            chip.MouseLeave += (_, _) => chip.Background = idle;
            chip.MouseLeftButtonDown += (_, e) => e.Handled = true;
            string pickedLbl = label;
            double pickedFactor = factor;
            chip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                SelectZoomLevel(pickedLbl, pickedFactor, fromKeyboard: false);
            };
            KeyboardNavHelper.MakeInteractive(
                chip,
                () => SelectZoomLevel(pickedLbl, pickedFactor, fromKeyboard: true),
                isLight,
                accessibleName: $"Zoom {pickedLbl}",
                cornerRadius: 15);
            RegisterControl($"zoom:{pickedLbl}", chip);
            _bar.Children.Add(chip);
        }

        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Close (also turns off lens)
        var closeBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.CloseX, "Close", false, OnEscapeClose, isLight, 14);
        RegisterControl("close", closeBtn);
        _bar.Children.Add(closeBtn);

        if (_pendingFocusKey is string key)
        {
            _pendingFocusKey = null;
            if (KeyboardNavHelper.IsKeyboardMode && _controls.TryGetValue(key, out var target))
            {
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => KeyboardNavHelper.FocusByKeyboard(target));
            }
        }
    }
}
