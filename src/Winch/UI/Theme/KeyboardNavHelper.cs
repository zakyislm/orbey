using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Winch.UI.Theme;

/// <summary>
/// Unified keyboard-only focus ring and interaction helper for Winch's custom Border-based controls.
/// Focus rings appear ONLY during keyboard navigation (Tab / Arrow / programmatic keyboard focus),
/// never on mouse clicks, and maintain >= 4.5:1 contrast in both Dark and Light themes.
/// </summary>
public static class KeyboardNavHelper
{
    private static readonly SolidColorBrush DarkRingCore = Freeze(new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)));
    private static readonly SolidColorBrush DarkRingHalo = Freeze(new SolidColorBrush(Color.FromArgb(0x4D, 0x93, 0xC5, 0xFD)));
    private static readonly SolidColorBrush LightRingCore = Freeze(new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8)));
    private static readonly SolidColorBrush LightRingHalo = Freeze(new SolidColorBrush(Color.FromArgb(0x3D, 0x25, 0x63, 0xEB)));

    private sealed class FocusMeta
    {
        public bool IsLight;
        public double ExplicitRadius;
        public double Outset;
        public KeyboardFocusAdorner? ActiveAdorner;
        public AdornerLayer? ActiveLayer;
        public bool Hooked;
    }

    private static readonly ConditionalWeakTable<FrameworkElement, FocusMeta> MetaMap = new();
    private static readonly ConditionalWeakTable<Window, object> AttachedWindows = new();
    private static readonly List<WeakReference<FrameworkElement>> ActiveAdorned = [];

    /// <summary>
    /// True while the user is navigating with the keyboard; cleared immediately on mouse press.
    /// </summary>
    public static bool IsKeyboardMode { get; private set; }

    private static SolidColorBrush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    /// <summary>
    /// Tracks keyboard vs mouse input mode on a Window and sets cyclic Tab navigation.
    /// </summary>
    public static void AttachWindow(Window window)
    {
        if (AttachedWindows.TryGetValue(window, out _)) return;
        AttachedWindows.Add(window, new object());

        KeyboardNavigation.SetTabNavigation(window, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(window, KeyboardNavigationMode.Continue);

        window.PreviewKeyDown += (_, e) =>
        {
            if (IsNavigationKey(e.Key))
            {
                IsKeyboardMode = true;
                if (Keyboard.FocusedElement is FrameworkElement fe && MetaMap.TryGetValue(fe, out FocusMeta? _))
                {
                    ShowRing(fe);
                }
            }
        };

        window.PreviewMouseDown += (_, e) =>
        {
            if (IsKeyboardMode)
            {
                IsKeyboardMode = false;
                HideAllRings();
            }

            if (e.OriginalSource is DependencyObject src && !IsInsideTextInput(src))
            {
                if (Keyboard.FocusedElement is FrameworkElement fe && fe is not TextBoxBase)
                {
                    Keyboard.ClearFocus();
                }
            }
        };

        window.Deactivated += (_, _) => HideAllRings();
    }

    public static bool IsNavigationKey(Key key) => key is
        Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right or
        Key.Home or Key.End or Key.PageUp or Key.PageDown or
        Key.F6 or Key.Apps;

    public static bool IsTextInputFocused() =>
        Keyboard.FocusedElement is TextBoxBase or PasswordBox;

    public static bool IsInsideTextInput(DependencyObject? source)
    {
        DependencyObject? cur = source;
        while (cur is not null)
        {
            if (cur is TextBoxBase or PasswordBox) return true;
            cur = cur is Visual ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    /// <summary>
    /// Focuses an element in keyboard navigation mode so the focus ring appears immediately.
    /// </summary>
    public static void FocusByKeyboard(UIElement? element)
    {
        if (element is null || !element.Focusable || !element.IsVisible || !element.IsEnabled) return;
        IsKeyboardMode = true;
        if (element.Focus())
        {
            if (element is FrameworkElement fe && MetaMap.TryGetValue(fe, out FocusMeta? _))
            {
                ShowRing(fe);
            }
        }
    }

    /// <summary>
    /// Makes a custom Border/FrameworkElement keyboard-focusable with a high-contrast focus ring
    /// and Enter/Space activation.
    /// </summary>
    public static void MakeInteractive(
        FrameworkElement element,
        Action onActivate,
        bool isLight,
        string? accessibleName = null,
        double cornerRadius = -1,
        double outset = 1.5,
        bool activateOnEnter = true,
        bool activateOnSpace = true,
        Func<bool>? canActivate = null)
    {
        AttachFocusRing(element, isLight, cornerRadius, outset, accessibleName);

        element.KeyDown += (_, e) =>
        {
            if (e.Handled || e.OriginalSource is TextBoxBase or PasswordBox) return;
            bool trigger = (activateOnEnter && e.Key == Key.Enter) || (activateOnSpace && e.Key == Key.Space);
            if (!trigger) return;
            if (canActivate is not null && !canActivate()) return;

            e.Handled = true;
            onActivate();
        };
    }

    /// <summary>
    /// Makes an element keyboard-focusable with our keyboard-only rounded focus ring,
    /// without binding default Enter/Space activation (for custom arrow/slider/segmented controls).
    /// </summary>
    public static void AttachFocusRing(
        FrameworkElement element,
        bool isLight,
        double cornerRadius = -1,
        double outset = 1.5,
        string? accessibleName = null)
    {
        element.Focusable = true;
        element.FocusVisualStyle = null;
        KeyboardNavigation.SetIsTabStop(element, true);

        if (!string.IsNullOrWhiteSpace(accessibleName))
        {
            AutomationProperties.SetName(element, accessibleName);
        }

        var meta = MetaMap.GetOrCreateValue(element);
        meta.IsLight = isLight;
        meta.ExplicitRadius = cornerRadius;
        meta.Outset = outset;

        if (meta.Hooked) return;
        meta.Hooked = true;

        element.GotKeyboardFocus += (_, _) =>
        {
            if (IsKeyboardMode) ShowRing(element);
        };
        element.LostKeyboardFocus += (_, _) => HideRing(element);
        element.Unloaded += (_, _) => HideRing(element);
        element.IsVisibleChanged += (_, _) =>
        {
            if (!element.IsVisible) HideRing(element);
        };
    }

    /// <summary>
    /// Updates light/dark theme metadata for an element whose colors are updated in-place.
    /// </summary>
    public static void UpdateRingTheme(FrameworkElement element, bool isLight)
    {
        if (!MetaMap.TryGetValue(element, out var meta)) return;
        meta.IsLight = isLight;
        if (meta.ActiveAdorner is not null)
        {
            meta.ActiveAdorner.SetTheme(isLight);
        }
    }

    /// <summary>
    /// Moves keyboard focus between sibling interactive controls in a horizontal toolbar or list.
    /// </summary>
    public static bool MoveFocusInList(IReadOnlyList<FrameworkElement> items, int delta, bool wrap = false)
    {
        if (items.Count == 0) return false;
        int cur = -1;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].IsKeyboardFocusWithin)
            {
                cur = i;
                break;
            }
        }

        int next;
        if (cur < 0)
        {
            next = delta >= 0 ? 0 : items.Count - 1;
        }
        else if (wrap)
        {
            next = (cur + delta % items.Count + items.Count) % items.Count;
        }
        else
        {
            next = Math.Clamp(cur + delta, 0, items.Count - 1);
            if (next == cur) return false;
        }

        FocusByKeyboard(items[next]);
        return true;
    }

    /// <summary>
    /// Attaches complete Up/Down/Home/End/Enter/Space/Escape keyboard navigation to a Popup menu.
    /// </summary>
    public static void AttachPopupMenuNavigation(
        System.Windows.Controls.Primitives.Popup popup,
        FrameworkElement menuRoot,
        IReadOnlyList<(Border Row, Action OnSelect)> rows,
        UIElement? returnFocusTarget,
        bool isLight,
        int initialIndex = 0)
    {
        menuRoot.Focusable = true;
        menuRoot.FocusVisualStyle = null;
        KeyboardNavigation.SetTabNavigation(menuRoot, KeyboardNavigationMode.Cycle);

        int focusedIdx = -1;
        bool restoreFocusOnClose = false;

        void SelectRow(int idx)
        {
            if (rows.Count == 0) return;
            focusedIdx = (idx % rows.Count + rows.Count) % rows.Count;
            FocusByKeyboard(rows[focusedIdx].Row);
        }

        for (int i = 0; i < rows.Count; i++)
        {
            int idx = i;
            var (row, action) = rows[i];
            AttachFocusRing(row, isLight, cornerRadius: 7, outset: 0.5);
            row.GotKeyboardFocus += (_, _) => focusedIdx = idx;
            row.KeyDown += (_, e) =>
            {
                if (e.Handled) return;
                if (e.Key is Key.Enter or Key.Space)
                {
                    e.Handled = true;
                    restoreFocusOnClose = false;
                    popup.IsOpen = false;
                    action();
                }
            };
        }

        menuRoot.PreviewMouseDown += (_, _) =>
        {
            IsKeyboardMode = false;
            HideAllRings();
        };

        menuRoot.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down)
            {
                e.Handled = true;
                SelectRow(focusedIdx < 0 ? 0 : focusedIdx + 1);
            }
            else if (e.Key == Key.Up)
            {
                e.Handled = true;
                SelectRow(focusedIdx < 0 ? rows.Count - 1 : focusedIdx - 1);
            }
            else if (e.Key == Key.Home)
            {
                e.Handled = true;
                SelectRow(0);
            }
            else if (e.Key == Key.End)
            {
                e.Handled = true;
                SelectRow(rows.Count - 1);
            }
            else if (e.Key is Key.Escape or Key.Tab)
            {
                e.Handled = true;
                restoreFocusOnClose = IsKeyboardMode;
                popup.IsOpen = false;
            }
            else if (e.Key is Key.Enter or Key.Space && focusedIdx < 0 && rows.Count > 0)
            {
                e.Handled = true;
                int pick = Math.Clamp(initialIndex, 0, rows.Count - 1);
                restoreFocusOnClose = false;
                popup.IsOpen = false;
                rows[pick].OnSelect();
            }
        };

        popup.Opened += (_, _) =>
        {
            menuRoot.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (!popup.IsOpen) return;
                if (IsKeyboardMode && rows.Count > 0)
                {
                    SelectRow(Math.Clamp(initialIndex, 0, rows.Count - 1));
                }
                else
                {
                    menuRoot.Focus();
                }
            });
        };

        popup.Closed += (_, _) =>
        {
            HideAllRings();
            if (restoreFocusOnClose && returnFocusTarget is FrameworkElement target)
            {
                target.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (target.IsLoaded && target.IsVisible && target.IsEnabled)
                    {
                        FocusByKeyboard(target);
                    }
                });
            }
        };
    }

    private static void ShowRing(FrameworkElement element)
    {
        if (!MetaMap.TryGetValue(element, out var meta)) return;
        if (!element.IsVisible) return;

        var layer = AdornerLayer.GetAdornerLayer(element);
        if (layer is null) return;

        if (meta.ActiveAdorner is not null)
        {
            meta.ActiveAdorner.SetTheme(meta.IsLight);
            meta.ActiveAdorner.InvalidateVisual();
            return;
        }

        double radius = meta.ExplicitRadius >= 0
            ? meta.ExplicitRadius
            : (element is Border b ? b.CornerRadius.TopLeft : 8.0);

        var adorner = new KeyboardFocusAdorner(element, radius, meta.Outset, meta.IsLight);
        layer.Add(adorner);
        meta.ActiveAdorner = adorner;
        meta.ActiveLayer = layer;
        ActiveAdorned.Add(new WeakReference<FrameworkElement>(element));
    }

    private static void HideRing(FrameworkElement element)
    {
        if (!MetaMap.TryGetValue(element, out var meta)) return;
        if (meta.ActiveAdorner is null) return;
        try
        {
            meta.ActiveLayer?.Remove(meta.ActiveAdorner);
        }
        catch { }
        meta.ActiveAdorner = null;
        meta.ActiveLayer = null;
    }

    public static void HideAllRings()
    {
        for (int i = ActiveAdorned.Count - 1; i >= 0; i--)
        {
            if (ActiveAdorned[i].TryGetTarget(out var el))
            {
                HideRing(el);
            }
        }
        ActiveAdorned.Clear();
    }

    private sealed class KeyboardFocusAdorner : Adorner
    {
        private readonly double _baseRadius;
        private readonly double _outset;
        private Pen _corePen;
        private Pen _haloPen;

        public KeyboardFocusAdorner(UIElement adornedElement, double baseRadius, double outset, bool isLight)
            : base(adornedElement)
        {
            _baseRadius = Math.Max(0, baseRadius);
            _outset = outset;
            IsHitTestVisible = false;
            SnapsToDevicePixels = false;
            _corePen = BuildPen(isLight ? LightRingCore : DarkRingCore, 1.8);
            _haloPen = BuildPen(isLight ? LightRingHalo : DarkRingHalo, 3.8);
        }

        public void SetTheme(bool isLight)
        {
            _corePen = BuildPen(isLight ? LightRingCore : DarkRingCore, 1.8);
            _haloPen = BuildPen(isLight ? LightRingHalo : DarkRingHalo, 3.8);
            InvalidateVisual();
        }

        private static Pen BuildPen(Brush brush, double thickness)
        {
            var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            return pen;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            if (size.Width < 2 || size.Height < 2) return;

            var rect = new Rect(0, 0, size.Width, size.Height);
            rect.Inflate(_outset, _outset);

            double r = Math.Min(_baseRadius + Math.Max(0, _outset), Math.Min(rect.Width, rect.Height) / 2.0);
            dc.DrawRoundedRectangle(null, _haloPen, rect, r, r);
            dc.DrawRoundedRectangle(null, _corePen, rect, r, r);
        }
    }
}
