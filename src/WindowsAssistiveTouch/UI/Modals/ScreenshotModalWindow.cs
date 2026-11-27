using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.Screenshot;
using WindowsAssistiveTouch.UI.Overlays;

namespace WindowsAssistiveTouch.UI.Modals;

public sealed class ScreenshotModalWindow : GlassModalWindow
{
    private static readonly string[] Modes = ["Region", "Fullscreen", "Free Form", "Full Page"];

    private readonly Action _onRestoreOrb;
    private readonly Border _shell = new();
    private readonly StackPanel _stack = new();
    private string _selectedMode = "Region";

    public ScreenshotModalWindow(SettingsService settingsService, Action onBackToPopup, Action onRestoreOrb)
        : base(settingsService, onBackToPopup, noActivate: false)
    {
        _onRestoreOrb = onRestoreOrb;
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
        _stack.Children.Add(ModalChromeBuilder.BuildHeader("Screenshot", HandleBackClick, HandleCloseClick, BeginWindowDrag, isLight));

        var seg = ModalChromeBuilder.CreateSegmentedControl(Modes, _selectedMode, picked =>
        {
            _selectedMode = picked;
            Rebuild();
        }, isLight);
        seg.HorizontalAlignment = HorizontalAlignment.Left;
        seg.Margin = new Thickness(0, 0, 0, 12);
        _stack.Children.Add(seg);

        var captureBtn = ModalChromeBuilder.CreatePillButton("Capture", true, () =>
        {
            _ = ExecuteCaptureAsync(_selectedMode);
        }, isLight);
        captureBtn.HorizontalAlignment = HorizontalAlignment.Right;
        _stack.Children.Add(captureBtn);
    }

    private async Task ExecuteCaptureAsync(string mode)
    {
        Hide();
        await Task.Delay(140); // Let modal disappear cleanly before capture

        switch (mode)
        {
            case "Fullscreen":
                var full = ScreenshotCaptureService.CaptureVirtualScreen().Image;
                FinishCapture(full);
                break;

            case "Region":
                var frameR = ScreenshotCaptureService.CaptureVirtualScreen();
                var ovR = new ScreenshotOverlayWindow(frameR, ScreenshotOverlayMode.Region, FinishCapture);
                ovR.Closed += (_, _) => _onRestoreOrb();
                ovR.Show();
                ovR.Activate();
                break;

            case "Free Form":
                var frameF = ScreenshotCaptureService.CaptureVirtualScreen();
                var ovF = new ScreenshotOverlayWindow(frameF, ScreenshotOverlayMode.FreeForm, FinishCapture);
                ovF.Closed += (_, _) => _onRestoreOrb();
                ovF.Show();
                ovF.Activate();
                break;

            case "Full Page":
                var page = await ScreenshotCaptureService.CaptureFullPageAsync();
                FinishCapture(page);
                break;
        }
    }

    private void FinishCapture(BitmapSource image)
    {
        var editor = new ScreenshotEditorWindow(SettingsService.Current, image, _onRestoreOrb);
        editor.Show();
        editor.Activate();
    }
}
