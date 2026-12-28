using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Winch.Core.Settings;
using Winch.Core.Win32;

namespace Winch.UI.Modals;

public class GlassModalWindow : Window
{
    protected readonly SettingsService SettingsService;
    protected readonly Action OnBackToPopup;
    protected readonly LiveGlassBackdrop GlassBackdrop;
    protected Grid? ResizeOverlay { get; private set; }
    protected bool HasUserResized { get; set; }
    private Grid? _contentLayer;

    protected GlassModalWindow(SettingsService settingsService, Action onBackToPopup, bool noActivate = false, double cornerRadius = 16)
    {
        SettingsService = settingsService;
        OnBackToPopup = onBackToPopup;

        LiquidGlassHelper.AttachGlassChrome(this);
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        GlassBackdrop = new LiveGlassBackdrop(this, cornerRadius: cornerRadius);
        GlassBackdrop.BackdropBrightnessChanged += _ =>
        {
            if (IsVisible) ApplyGlassTheme();
        };

        SourceInitialized += (_, _) =>
        {
            LiquidGlassHelper.ConfigureOverlayWindow(this, noActivate);
            ApplyGlassTheme();
        };

        Theme.KeyboardNavHelper.AttachWindow(this);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Handled) return;

            if (e.Key == Key.Escape)
            {
                if (!HandleEscapeKey())
                {
                    OnEscapeClose();
                }
                e.Handled = true;
                return;
            }

            bool isBackCombo =
                (e.Key == Key.System && e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) ||
                e.Key == Key.BrowserBack;
            if (isBackCombo && CanNavigateBack && !Theme.KeyboardNavHelper.IsTextInputFocused())
            {
                HandleBackClick();
                e.Handled = true;
            }
        };
    }

    protected virtual bool CanNavigateBack => true;

    /// <summary>
    /// Override to dismiss nested modal layers (context menu, inline edit, select mode, search) before closing.
    /// Return true if Escape was consumed by an inner layer.
    /// </summary>
    protected virtual bool HandleEscapeKey() => false;

    /// <summary>
    /// Override when closing via Escape needs extra cleanup (e.g. stopping Zoom lens or Voice capture).
    /// </summary>
    protected virtual void OnEscapeClose() => HandleCloseClick();

    protected bool EffectiveIsLight =>
        ThemeHelper.ResolveIsLight(SettingsService.Current, GlassBackdrop.IsBrightBackdrop);

    public virtual void ApplyGlassTheme()
    {
        bool isGlass = !string.Equals(SettingsService.Current.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);
        GlassBackdrop.IsEnabled = isGlass;
        if (isGlass)
        {
            GlassBackdrop.SetBlur(SettingsService.Current.GlassBlur);
        }

        bool isLight = EffectiveIsLight;
        Resources["ScrollThumbBrush"] = ModalChromeBuilder.ScrollThumb(isLight);
        Resources["ScrollThumbHoverBrush"] = ModalChromeBuilder.ScrollThumbHover(isLight);
    }

    protected Grid WrapWithGlassBackdrop(UIElement foregroundShell)
    {
        if (GlassBackdrop.Host.Parent is System.Windows.Controls.Panel oldParent)
        {
            oldParent.Children.Remove(GlassBackdrop.Host);
        }
        var layer = new Grid();
        layer.Children.Add(GlassBackdrop.Host);
        layer.Children.Add(foregroundShell);
        _contentLayer = layer;
        return layer;
    }

    protected void EnableUserResize(
        ModalResizeAxes axes,
        double minWidth = 0,
        double minHeight = 0,
        double maxWidth = 0,
        double maxHeight = 0)
    {
        if (_contentLayer is null) return;
        if (minWidth > 0) MinWidth = minWidth;
        if (minHeight > 0) MinHeight = minHeight;
        if (maxWidth > 0) MaxWidth = maxWidth;
        if (maxHeight > 0) MaxHeight = maxHeight;

        if (ResizeOverlay is not null)
        {
            _contentLayer.Children.Remove(ResizeOverlay);
        }

        ResizeOverlay = ModalResizeHelper.CreateResizeOverlay(
            this,
            axes,
            minWidth: minWidth,
            minHeight: minHeight,
            maxWidth: maxWidth,
            maxHeight: maxHeight,
            onResizeStart: () => GlassBackdrop.BeginDrag(),
            onResized: () =>
            {
                HasUserResized = true;
                OnUserResized();
            },
            onResizeEnd: () => GlassBackdrop.EndDrag());

        _contentLayer.Children.Add(ResizeOverlay);
    }

    protected virtual void OnUserResized() { }

    public void ShowNearAnchor(Window anchor, bool activate = true)
    {
        bool isGlass = !string.Equals(SettingsService.Current.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);
        GlassBackdrop.IsEnabled = isGlass;
        if (isGlass)
        {
            GlassBackdrop.SetBlur(SettingsService.Current.GlassBlur);
        }

        double contentW = 0, contentH = 0;
        if (SizeToContent != SizeToContent.Manual && Content is UIElement content)
        {
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            contentW = content.DesiredSize.Width;
            contentH = content.DesiredSize.Height;
        }

        WindowPositionHelper.PlaceNearAnchor(this, anchor);

        double capW = ActualWidth > 0 ? ActualWidth
            : (!double.IsNaN(Width) ? Width : Math.Max(MinWidth, Math.Max(DesiredSize.Width, contentW)));
        double capH = ActualHeight > 0 ? ActualHeight
            : (!double.IsNaN(Height) ? Height : Math.Max(MinHeight, Math.Max(DesiredSize.Height, contentH)));

        if (isGlass && !IsVisible && capW > 1 && capH > 1)
        {
            GlassBackdrop.CaptureRegion(Left, Top, capW, capH, anchor);
        }

        ApplyGlassTheme();
        ShowActivated = activate;
        bool wasVisible = IsVisible && Equals(Tag, "open");
        if (!wasVisible && Content is UIElement prepEl)
        {
            Theme.MotionHelper.PrepareModalPopIn(this, prepEl);
        }
        Show();
        WindowPositionHelper.PlaceNearAnchor(this, anchor);
        if (!wasVisible && Content is UIElement rootEl)
        {
            Theme.MotionHelper.PlayModalPopIn(this, rootEl);
        }
        if (activate) Activate();
    }

    public event Action? ClosingStarted;

    public void HideSmooth(Action? onHidden = null)
    {
        ClosingStarted?.Invoke();
        if (Content is UIElement rootEl)
        {
            Theme.MotionHelper.HideSmooth(this, rootEl, onHidden);
        }
        else
        {
            Hide();
            onHidden?.Invoke();
        }
    }

    protected async void HandleBackClick()
    {
        HideSmooth();
        await Task.Delay(32);
        OnBackToPopup();
    }

    protected void HandleCloseClick() => HideSmooth();

    protected void BeginWindowDrag(MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            GlassBackdrop.BeginDrag();
            try
            {
                DragMove();
                WindowPositionHelper.ClampInsideScreen(this);
            }
            finally
            {
                GlassBackdrop.EndDrag();
            }
        }
    }
}
