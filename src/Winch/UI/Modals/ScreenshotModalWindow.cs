using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Winch.Core.Settings;
using Winch.Features.Screenshot;
using Winch.UI.Overlays;
using Winch.UI.Theme;

namespace Winch.UI.Modals;

/// <summary>
/// Compact Win+Shift+S style Floating Glass Pill for Screenshot capture modes.
/// Layout: [ &lt; ] | [ Rectangle ] [ Fullscreen ] [ Free Form ] [ Full Page ] | [ Capture ] | [ x ]
/// </summary>
public sealed class ScreenshotModalWindow : GlassModalWindow
{
    private static readonly string[] ValidModes = ["Rectangle", "Fullscreen", "Free Form", "Full Page"];

    private readonly Action _onRestoreOrb;
    private readonly Border _shell = new();
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<FrameworkElement> _toolbarButtons = [];
    private readonly Dictionary<string, FrameworkElement> _controls = new();
    private string _selectedMode = "Rectangle";
    private string? _pendingFocusKey;

    public ScreenshotModalWindow(SettingsService settingsService, Action onBackToPopup, Action onRestoreOrb)
        : base(settingsService, onBackToPopup, noActivate: false, cornerRadius: 24)
    {
        _onRestoreOrb = onRestoreOrb;
        SyncDefaultMode();
        Height = 48;
        SizeToContent = SizeToContent.Width;

        _shell.CornerRadius = new CornerRadius(24);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(8, 0, 8, 0);
        _shell.Cursor = Cursors.SizeAll;
        _shell.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);
        _shell.Child = _bar;
        Content = WrapWithGlassBackdrop(_shell);

        PreviewKeyDown += OnPreviewKeyDown;
        Rebuild();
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
        if (e.Key == Key.Back && Keyboard.Modifiers == ModifierKeys.None)
        {
            HandleBackClick();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            int modeIdx = e.Key switch
            {
                Key.D1 or Key.NumPad1 => 0,
                Key.D2 or Key.NumPad2 => 1,
                Key.D3 or Key.NumPad3 => 2,
                Key.D4 or Key.NumPad4 => 3,
                _ => -1
            };
            if (modeIdx >= 0 && modeIdx < ValidModes.Length)
            {
                SelectMode(ValidModes[modeIdx], focusTargetKey: "capture");
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter && !_toolbarButtons.Any(b => b.IsKeyboardFocusWithin))
            {
                _ = ExecuteCaptureAsync(_selectedMode);
                e.Handled = true;
            }
        }
    }

    private void SelectMode(string mode, string? focusTargetKey = null)
    {
        bool alreadySelected = _selectedMode == mode;
        _selectedMode = mode;
        if (alreadySelected && focusTargetKey is null && KeyboardNavHelper.IsKeyboardMode)
        {
            _ = ExecuteCaptureAsync(_selectedMode);
            return;
        }
        if (KeyboardNavHelper.IsKeyboardMode)
        {
            _pendingFocusKey = focusTargetKey ?? $"mode:{mode}";
        }
        Rebuild();
    }

    private void SyncDefaultMode()
    {
        string def = SettingsService.Current.Screenshot.DefaultType;
        if (Array.IndexOf(ValidModes, def) >= 0) _selectedMode = def;
    }

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        SyncDefaultMode();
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

        // Back to Popup
        var backBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.ChevronLeft, "Back", false, HandleBackClick, isLight, 15);
        RegisterControl("back", backBtn);
        _bar.Children.Add(backBtn);
        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Capture Modes (4)
        AddModeBtn("Rectangle", "Rectangle", LucideIcons.Square, isLight, RegisterControl);
        AddModeBtn("Fullscreen", "Fullscreen", LucideIcons.Scan, isLight, RegisterControl);
        AddModeBtn("Free Form", "Freeform", LucideIcons.Lasso, isLight, RegisterControl);
        AddModeBtn("Full Page", "Full page", LucideIcons.MoveVertical, isLight, RegisterControl);

        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Capture CTA pill
        var capBtn = ModalChromeBuilder.CreatePillButton("Capture", true, () => _ = ExecuteCaptureAsync(_selectedMode), isLight);
        capBtn.CornerRadius = new CornerRadius(15);
        capBtn.Height = 30;
        capBtn.Padding = new Thickness(14, 0, 14, 0);
        capBtn.VerticalAlignment = VerticalAlignment.Center;
        RegisterControl("capture", capBtn);
        _bar.Children.Add(capBtn);

        _bar.Children.Add(ModalChromeBuilder.CreatePillDivider(isLight));

        // Close
        var closeBtn = ModalChromeBuilder.CreatePillIconButton(
            LucideIcons.CloseX, "Close", false, HandleCloseClick, isLight, 14);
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

    private void AddModeBtn(string mode, string tooltip, string iconPath, bool isLight, Action<string, FrameworkElement> register)
    {
        var btn = ModalChromeBuilder.CreatePillIconButton(
            iconPath, tooltip, _selectedMode == mode, () => SelectMode(mode), isLight, 15);
        btn.Margin = new Thickness(2, 0, 2, 0);
        register($"mode:{mode}", btn);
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
