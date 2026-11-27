using System.Windows;
using System.Windows.Controls;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.UI.Overlays;

namespace WindowsAssistiveTouch.UI.Modals;

public sealed class ZoomModalWindow : GlassModalWindow
{
    private static readonly string[] Levels = ["100%", "150%", "200%", "300%"];

    private readonly ZoomLensWindow _lens = new();
    private readonly Border _shell = new();
    private readonly StackPanel _stack = new();
    private string _selected = "100%";

    public ZoomModalWindow(SettingsService settingsService, Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: false)
    {
        MinWidth = 340;
        SizeToContent = SizeToContent.WidthAndHeight;

        _shell.CornerRadius = new CornerRadius(16);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(16);
        _shell.Child = _stack;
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

        _stack.Children.Clear();
        _stack.Children.Add(ModalChromeBuilder.BuildHeader("Zoom", HandleBackClick, () =>
        {
            _selected = "100%";
            _lens.StopZoom();
            HandleCloseClick();
        }, BeginWindowDrag, isLight));

        var seg = ModalChromeBuilder.CreateSegmentedControl(Levels, _selected, picked =>
        {
            _selected = picked;
            Rebuild();
            switch (picked)
            {
                case "150%": _lens.StartZoom(1.5); break;
                case "200%": _lens.StartZoom(2.0); break;
                case "300%": _lens.StartZoom(3.0); break;
                default: _lens.StopZoom(); break;
            }
        }, isLight);
        seg.HorizontalAlignment = HorizontalAlignment.Left;
        _stack.Children.Add(seg);
    }
}
