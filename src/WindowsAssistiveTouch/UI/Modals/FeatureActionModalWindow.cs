using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindowsAssistiveTouch.Core.Settings;

namespace WindowsAssistiveTouch.UI.Modals;

public sealed class FeatureActionModalWindow : GlassModalWindow
{
    private readonly string _title;
    private readonly string[] _tabs;
    private readonly Border _shell = new();
    private readonly StackPanel _stack = new();
    private string _selectedTab;

    public FeatureActionModalWindow(
        SettingsService settingsService,
        string title,
        string[] tabs,
        Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: false)
    {
        _title = title;
        _tabs = tabs;
        _selectedTab = tabs.Length > 0 ? tabs[0] : string.Empty;

        MinWidth = 340;
        SizeToContent = SizeToContent.WidthAndHeight;

        _shell.CornerRadius = new CornerRadius(16);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(16);
        _shell.Child = _stack;
        Content = WrapWithGlassBackdrop(_shell);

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
        _stack.Children.Add(ModalChromeBuilder.BuildHeader(_title, HandleBackClick, HandleCloseClick, BeginWindowDrag, isLight));

        if (_tabs.Length > 0)
        {
            var seg = ModalChromeBuilder.CreateSegmentedControl(_tabs, _selectedTab, picked =>
            {
                _selectedTab = picked;
                Rebuild();
            }, isLight);
            seg.HorizontalAlignment = HorizontalAlignment.Left;
            _stack.Children.Add(seg);
        }
    }
}
