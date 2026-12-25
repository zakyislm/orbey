using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.UI.Overlays;
using WindowsAssistiveTouch.UI.Theme;

namespace WindowsAssistiveTouch.UI.Modals;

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
    private string _selected = "1×";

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
        Rebuild();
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

        // Back
        _bar.Children.Add(ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.ChevronLeft, "Back", false, HandleBackClick, isLight, 15));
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
                _selected = pickedLbl;
                Rebuild();
                if (pickedFactor > 1.0) _lens.StartZoom(pickedFactor);
                else _lens.StopZoom();
            };
            _bar.Children.Add(chip);
        }

        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Close (also turns off lens)
        _bar.Children.Add(ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.CloseX, "Close", false, () =>
            {
                _selected = "1×";
                _lens.StopZoom();
                HandleCloseClick();
            }, isLight, 14));
    }
}
