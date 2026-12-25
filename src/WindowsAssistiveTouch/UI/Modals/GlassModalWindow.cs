using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;

namespace WindowsAssistiveTouch.UI.Modals;

public class GlassModalWindow : Window
{
    protected readonly SettingsService SettingsService;
    protected readonly Action OnBackToPopup;
    protected readonly LiveGlassBackdrop GlassBackdrop;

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

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) HideSmooth();
        };
    }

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
        return layer;
    }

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

    protected void HandleBackClick()
    {
        HideSmooth();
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
