using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.Screenshot;
using WindowsAssistiveTouch.UI.Overlays;
using WindowsAssistiveTouch.UI.Theme;

namespace WindowsAssistiveTouch.UI.Modals;

/// <summary>
/// Compact Win+Shift+S style Floating Glass Pill for Screenshot capture modes.
/// Layout: [ &lt; ] | [ Rectangle ] [ Fullscreen ] [ Free Form ] [ Full Page ] | [ Capture ] | [ x ]
/// </summary>
public sealed class ScreenshotModalWindow : GlassModalWindow
{
    private readonly Action _onRestoreOrb;
    private readonly Border _shell = new();
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private string _selectedMode = "Rectangle";

    public ScreenshotModalWindow(SettingsService settingsService, Action onBackToPopup, Action onRestoreOrb)
        : base(settingsService, onBackToPopup, noActivate: false, cornerRadius: 24)
    {
        _onRestoreOrb = onRestoreOrb;
        Height = 48;
        SizeToContent = SizeToContent.Width;

        _shell.CornerRadius = new CornerRadius(24);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(8, 0, 8, 0);
        _shell.Cursor = Cursors.SizeAll;
        _shell.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);
        _shell.Child = _bar;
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

        _bar.Children.Clear();

        // Back to Popup
        _bar.Children.Add(ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.ChevronLeft, "Back", false, HandleBackClick, isLight, 15));
        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Capture Modes (4)
        AddModeBtn("Rectangle", LucideIcons.Square, isLight);
        AddModeBtn("Fullscreen", LucideIcons.Scan, isLight);
        AddModeBtn("Free Form", LucideIcons.Lasso, isLight);
        AddModeBtn("Full Page", LucideIcons.MoveVertical, isLight);

        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Capture CTA pill
        var capBtn = ModalChromeBuilder.CreatePillButton("Capture", true, () => _ = ExecuteCaptureAsync(_selectedMode), isLight);
        capBtn.CornerRadius = new CornerRadius(15);
        capBtn.Height = 30;
        capBtn.Padding = new Thickness(14, 0, 14, 0);
        capBtn.VerticalAlignment = VerticalAlignment.Center;
        _bar.Children.Add(capBtn);

        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Close
        _bar.Children.Add(ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.CloseX, "Close", false, HandleCloseClick, isLight, 14));
    }

    private void AddModeBtn(string mode, string iconPath, bool isLight)
    {
        var btn = ModalChromeBuilder.CreatePillIconButton(
            iconPath, mode, _selectedMode == mode, () =>
            {
                _selectedMode = mode;
                Rebuild();
            }, isLight, 15);
        btn.Margin = new Thickness(2, 0, 2, 0);
        _bar.Children.Add(btn);
    }

    private async Task ExecuteCaptureAsync(string mode)
    {
        Hide();
        await Task.Delay(140);

        switch (mode)
        {
            case "Fullscreen":
                var full = ScreenshotCaptureService.CaptureVirtualScreen().Image;
                FinishCapture(full, showDimensions: true);
                break;

            case "Rectangle":
                var frameR = ScreenshotCaptureService.CaptureVirtualScreen();
                var ovR = new ScreenshotOverlayWindow(frameR, ScreenshotOverlayMode.Region, img => FinishCapture(img, showDimensions: true));
                ovR.Closed += (_, _) => _onRestoreOrb();
                ovR.Show();
                ovR.Activate();
                break;

            case "Free Form":
                var frameF = ScreenshotCaptureService.CaptureVirtualScreen();
                var ovF = new ScreenshotOverlayWindow(frameF, ScreenshotOverlayMode.FreeForm, img => FinishCapture(img, showDimensions: false));
                ovF.Closed += (_, _) => _onRestoreOrb();
                ovF.Show();
                ovF.Activate();
                break;

            case "Full Page":
                var page = await ScreenshotCaptureService.CaptureFullPageAsync();
                FinishCapture(page, showDimensions: true);
                break;
        }
    }

    private void FinishCapture(BitmapSource image, bool showDimensions)
    {
        var editor = new ScreenshotEditorWindow(SettingsService.Current, image, _onRestoreOrb, showDimensions);
        editor.Show();
        editor.Activate();
    }
}
