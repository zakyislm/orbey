using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;
using Orby.Core.Features;
using Orby.Core.Settings;
using Orby.Features.Voice;
using Orby.Storage;
using Orby.UI.Theme;

namespace Orby.UI.Modals;

public sealed class SettingsModalWindow : GlassModalWindow
{
    private sealed record NavEntry(string Key, string IconPath, FeatureId? FeatureId);

    private static readonly NavEntry[] GeneralEntries =
    [
        new("Appearance", LucideIcons.SlidersHorizontal, null),
        new("System", LucideIcons.LayoutGrid, null)
    ];

    private static readonly NavEntry[] ToolEntries =
    [
        new("Screenshot", LucideIcons.Scan, FeatureId.Screenshot),
        new("Clipboard", LucideIcons.Clipboard, FeatureId.Clipboard),
        new("Performance", LucideIcons.Activity, FeatureId.Performance),
        new("Dropper", LucideIcons.Inbox, FeatureId.Dropper),
        new("Voice", LucideIcons.Mic, FeatureId.VoiceToText),
        new("Record", LucideIcons.Video, FeatureId.ScreenRecord),
        new("Zoom", LucideIcons.ZoomIn, FeatureId.Zoom),
        new("Lyrics", LucideIcons.Music, FeatureId.Lyrics)
    ];

    private static readonly (string Name, string Hex)[] OrbColorPresets =
    [
        ("Classic", "#FFFFFF"),
        ("Sky", "#60A5FA"),
        ("Violet", "#A78BFA"),
        ("Mint", "#34D399"),
        ("Amber", "#FBBF24"),
        ("Rose", "#FB7185")
    ];

    private readonly FeatureRegistry _registry;
    private readonly Action _onSettingsChanged;
    private readonly Action _onExitApp;
    private readonly Action? _onClearClipboard;
    private readonly Action? _onClearDropper;

    private readonly Border _shell = new();
    private readonly Border _sideBorder = new();
    private readonly StackPanel _sidebar = new();
    private readonly Border _headerHost = new();
    private readonly ScrollViewer _rightScroll = new();
    private readonly StackPanel _contentHost = new();

    private readonly Dictionary<string, Border> _sidebarItems = new();
    private readonly List<string> _sidebarOrder = [];
    private readonly Dictionary<string, FrameworkElement> _focusTargets = new();
    private readonly List<UIElement> _disableableGroups = [];
    private Viewbox? _activeHeaderIcon;
    private TextBlock? _zoomBodyDesc;

    private string _activeSection = "Appearance";
    private bool _renderedIsLight;
    private bool _suppressSelfRebuild;
    private bool _whisperDownloading;
    private int _whisperProgressPct;
    private CancellationTokenSource? _whisperDownloadCts;
    private TextBlock? _whisperDescTb;
    private TextBlock? _whisperBtnPctTb;
    private bool _pendingFocusSidebar;
    private string? _pendingFocusKey;

    public SettingsModalWindow(
        SettingsService settingsService,
        FeatureRegistry registry,
        Action onBackToPopup,
        Action onSettingsChanged,
        Action onExitApp,
        Action? onClearClipboard = null,
        Action? onClearDropper = null)
        : base(settingsService, onBackToPopup, noActivate: false, cornerRadius: 22)
    {
        _registry = registry;
        _onSettingsChanged = onSettingsChanged;
        _onExitApp = onExitApp;
        _onClearClipboard = onClearClipboard;
        _onClearDropper = onClearDropper;

        Width = 680;
        Height = 480;
        SizeToContent = SizeToContent.Manual;

        _shell.CornerRadius = new CornerRadius(22);
        _shell.BorderThickness = new Thickness(1);
        _shell.ClipToBounds = true;
        _shell.HorizontalAlignment = HorizontalAlignment.Stretch;
        _shell.VerticalAlignment = VerticalAlignment.Stretch;

        var rootGrid = new Grid();
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(184) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _sideBorder.BorderThickness = new Thickness(0, 0, 1, 0);
        _sideBorder.CornerRadius = new CornerRadius(21, 0, 0, 21);

        _sidebar.Margin = new Thickness(12, 16, 12, 14);
        var sideScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            FocusVisualStyle = null,
            Content = _sidebar
        };
        sideScroll.GotKeyboardFocus += (_, e) =>
        {
            if (KeyboardNavHelper.IsKeyboardMode && e.NewFocus is FrameworkElement fe)
            {
                SmoothScrollHelper.EnsureVisible(sideScroll, fe, 12, 12);
            }
        };
        _sideBorder.Child = sideScroll;
        Grid.SetColumn(_sideBorder, 0);
        rootGrid.Children.Add(_sideBorder);

        rootGrid.SizeChanged += (_, _) =>
        {
            if (rootGrid.ActualWidth > 0 && rootGrid.ActualHeight > 0)
            {
                rootGrid.Clip = new RectangleGeometry(
                    new Rect(0, 0, rootGrid.ActualWidth, rootGrid.ActualHeight), 21, 21);
            }
        };

        var rightGrid = new Grid();

        var rightStack = new StackPanel();
        _headerHost.Margin = new Thickness(20, 16, 20, 0);
        _contentHost.Margin = new Thickness(20, 10, 20, 20);
        rightStack.Children.Add(_headerHost);
        rightStack.Children.Add(_contentHost);

        _rightScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _rightScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _rightScroll.Focusable = false;
        _rightScroll.FocusVisualStyle = null;
        _rightScroll.Content = rightStack;
        _rightScroll.GotKeyboardFocus += (_, e) =>
        {
            if (KeyboardNavHelper.IsKeyboardMode && e.NewFocus is FrameworkElement fe)
            {
                SmoothScrollHelper.EnsureVisible(_rightScroll, fe, 16, 18);
            }
        };
        rightGrid.Children.Add(_rightScroll);

        var topDragStrip = new Border
        {
            Height = 12,
            VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll
        };
        topDragStrip.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);
        rightGrid.Children.Add(topDragStrip);

        Grid.SetColumn(rightGrid, 1);
        rootGrid.Children.Add(rightGrid);

        _shell.Child = rootGrid;
        Content = WrapWithGlassBackdrop(_shell);
        EnableUserResize(ModalResizeAxes.Both, minWidth: 580, minHeight: 360);
        Closed += (_, _) => _whisperDownloadCts?.Cancel();

        Rebuild();
    }

    protected override bool HandleEscapeKey()
    {
        if (KeyboardNavHelper.IsTextInputFocused())
        {
            Keyboard.ClearFocus();
            return true;
        }
        return false;
    }

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        if (!_suppressSelfRebuild) Rebuild();
    }

    private bool IsLight => EffectiveIsLight;

    private static SolidColorBrush GroupLabelBrush(bool isLight) =>
        new(isLight ? Color.FromArgb(0x94, 0x11, 0x11, 0x16) : Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF));

    private static SolidColorBrush CardSurfaceBrush(bool isLight) =>
        new(isLight ? Color.FromArgb(0x0B, 0x11, 0x11, 0x16) : Color.FromArgb(0x0B, 0xFF, 0xFF, 0xFF));

    private static SolidColorBrush HairlineBrush(bool isLight) =>
        new(isLight ? Color.FromArgb(0x16, 0x11, 0x11, 0x16) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));

    private bool IsToolEnabled(FeatureId id)
    {
        var s = SettingsService.Current;
        return id switch
        {
            FeatureId.Screenshot => s.Screenshot.Enabled,
            FeatureId.Clipboard => s.Clipboard.Enabled,
            FeatureId.Performance => s.Performance.Enabled,
            FeatureId.Dropper => s.Dropper.Enabled,
            FeatureId.VoiceToText => s.VoiceToText.Enabled,
            FeatureId.ScreenRecord => s.ScreenRecord.Enabled,
            FeatureId.Zoom => s.Zoom.Enabled,
            FeatureId.Lyrics => s.Lyrics.Enabled,
            _ => true
        };
    }

    private void SetToolEnabled(FeatureId id, bool enabled)
    {
        var s = SettingsService.Current;
        switch (id)
        {
            case FeatureId.Screenshot: s.Screenshot.Enabled = enabled; break;
            case FeatureId.Clipboard: s.Clipboard.Enabled = enabled; break;
            case FeatureId.Performance: s.Performance.Enabled = enabled; break;
            case FeatureId.Dropper: s.Dropper.Enabled = enabled; break;
            case FeatureId.VoiceToText: s.VoiceToText.Enabled = enabled; break;
            case FeatureId.ScreenRecord: s.ScreenRecord.Enabled = enabled; break;
            case FeatureId.Zoom: s.Zoom.Enabled = enabled; break;
            case FeatureId.Lyrics: s.Lyrics.Enabled = enabled; break;
        }
        _registry.SetEnabled(id, enabled);
        SaveAndNotify();
    }

    private void Rebuild()
    {
        bool isLight = IsLight;
        _renderedIsLight = isLight;
        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);
        _sideBorder.Background = new SolidColorBrush(isLight
            ? Color.FromArgb(0x0B, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x09, 0xFF, 0xFF, 0xFF));
        _sideBorder.BorderBrush = new SolidColorBrush(isLight
            ? Color.FromArgb(0x1A, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));

        BuildSidebar(isLight);
        BuildSectionContent(isLight);
    }

    private void BuildSidebar(bool isLight)
    {
        _sidebar.Children.Clear();
        _sidebarItems.Clear();
        _sidebarOrder.Clear();

        var topHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 14),
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll
        };
        topHeader.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);

        var backBtn = ModalChromeBuilder.CreateCircleIconButton(
            LucideIcons.ChevronLeft, 13, 13, HandleBackClick, isLight, tooltip: "Back");
        backBtn.Margin = new Thickness(0, 0, 8, 0);
        topHeader.Children.Add(backBtn);

        topHeader.Children.Add(new TextBlock
        {
            Text = "Settings",
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        _sidebar.Children.Add(topHeader);

        AddSidebarGroupHeader("General", isLight, topMargin: 0);
        foreach (var entry in GeneralEntries) AddSidebarNavRow(entry, isLight);

        AddSidebarGroupHeader("Tools", isLight, topMargin: 12);
        foreach (var entry in ToolEntries) AddSidebarNavRow(entry, isLight);
    }

    private void AddSidebarGroupHeader(string text, bool isLight, double topMargin)
    {
        _sidebar.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = GroupLabelBrush(isLight),
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(10, topMargin, 0, 5)
        });
    }

    private void AddSidebarNavRow(NavEntry entry, bool isLight)
    {
        bool isAct = entry.Key == _activeSection;
        bool isEnabled = entry.FeatureId is null || IsToolEnabled(entry.FeatureId.Value);

        var rowPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        var ico = LucideIcons.Create(
            entry.IconPath,
            13,
            isAct ? ModalChromeBuilder.TextPrimary(isLight) : ModalChromeBuilder.TextSecondary(isLight),
            1.85);
        ico.Margin = new Thickness(0, 0, 9, 0);
        rowPanel.Children.Add(ico);

        rowPanel.Children.Add(new TextBlock
        {
            Text = entry.Key,
            Foreground = isAct ? ModalChromeBuilder.TextPrimary(isLight) : ModalChromeBuilder.TextSecondary(isLight),
            FontSize = 11.5,
            FontWeight = isAct ? FontWeights.SemiBold : FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        });

        var idleBg = isAct ? ModalChromeBuilder.SurfaceHover(isLight) : Brushes.Transparent;
        var hoverBg = isAct ? ModalChromeBuilder.SurfaceHover(isLight) : ModalChromeBuilder.SurfaceRow(isLight);

        var item = new Border
        {
            Height = 30,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(0, 1, 0, 1),
            Background = idleBg,
            Opacity = isEnabled ? 1.0 : (isAct ? 0.78 : 0.45),
            Cursor = Cursors.Hand,
            Child = rowPanel
        };

        void SelectSection(bool fromKeyboard)
        {
            if (_activeSection == entry.Key) return;
            _activeSection = entry.Key;
            _pendingFocusSidebar = fromKeyboard;
            SmoothScrollHelper.SnapTo(_rightScroll, 0);
            Rebuild();
            MotionHelper.PlayContentFadeSlide(_contentHost);
        }

        item.MouseEnter += (_, _) => { if (!isAct) item.Background = hoverBg; };
        item.MouseLeave += (_, _) => { if (!isAct) item.Background = idleBg; };
        item.MouseLeftButtonUp += (_, _) => SelectSection(fromKeyboard: false);

        KeyboardNavHelper.AttachFocusRing(item, isLight, cornerRadius: 10, outset: 1.0, accessibleName: entry.Key);
        item.KeyDown += (_, e) =>
        {
            if (e.Handled) return;
            if (e.Key is Key.Enter or Key.Space)
            {
                e.Handled = true;
                SelectSection(fromKeyboard: true);
            }
            else if (e.Key is Key.Up or Key.Down or Key.Home or Key.End)
            {
                int idx = _sidebarOrder.IndexOf(entry.Key);
                if (idx < 0 || _sidebarOrder.Count == 0) return;
                int nextIdx = e.Key switch
                {
                    Key.Up => Math.Max(0, idx - 1),
                    Key.Down => Math.Min(_sidebarOrder.Count - 1, idx + 1),
                    Key.Home => 0,
                    Key.End => _sidebarOrder.Count - 1,
                    _ => idx
                };
                e.Handled = true;
                string nextKey = _sidebarOrder[nextIdx];
                if (nextKey != _activeSection)
                {
                    _activeSection = nextKey;
                    _pendingFocusSidebar = true;
                    SmoothScrollHelper.SnapTo(_rightScroll, 0);
                    Rebuild();
                    MotionHelper.PlayContentFadeSlide(_contentHost);
                }
                else if (_sidebarItems.TryGetValue(nextKey, out var sameRow))
                {
                    KeyboardNavHelper.FocusByKeyboard(sameRow);
                }
            }
            else if (e.Key == Key.Right)
            {
                e.Handled = true;
                FocusFirstRightPaneControl();
            }
        };

        _sidebarOrder.Add(entry.Key);
        _sidebarItems[entry.Key] = item;
        _sidebar.Children.Add(item);
    }

    private void FocusFirstRightPaneControl()
    {
        var target = FindFirstFocusable(_contentHost) ?? FindFirstFocusable(_headerHost);
        if (target is not null)
        {
            KeyboardNavHelper.FocusByKeyboard(target);
        }
    }

    private static FrameworkElement? FindFirstFocusable(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement ui && (!ui.IsVisible || !ui.IsEnabled)) continue;
            if (child is FrameworkElement fe && fe.Focusable && KeyboardNavigation.GetIsTabStop(fe))
            {
                return fe;
            }
            var nested = FindFirstFocusable(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private NavEntry? FindEntry(string key) =>
        GeneralEntries.FirstOrDefault(e => e.Key == key)
        ?? ToolEntries.FirstOrDefault(e => e.Key == key);

    private Grid BuildPaneHeader(NavEntry? entry, bool isLight)
    {
        var bar = new Grid
        {
            Margin = new Thickness(0, 0, 0, 6),
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll
        };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);

        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        _activeHeaderIcon = null;
        if (entry?.FeatureId is FeatureId fid)
        {
            bool enabled = IsToolEnabled(fid);
            _activeHeaderIcon = LucideIcons.Create(entry.IconPath, 15, ModalChromeBuilder.TextPrimary(isLight), 1.9);
            _activeHeaderIcon.Margin = new Thickness(0, 0, 9, 0);
            _activeHeaderIcon.Opacity = enabled ? 1.0 : 0.45;
            left.Children.Add(_activeHeaderIcon);
        }

        left.Children.Add(new TextBlock
        {
            Text = _activeSection,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(left, 0);
        bar.Children.Add(left);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (entry?.FeatureId is FeatureId toolId)
        {
            bool enabled = IsToolEnabled(toolId);
            Border? masterToggle = null;
            masterToggle = CreateToggleSwitch(enabled, newVal =>
            {
                SetToolEnabled(toolId, newVal);
                ApplyLiveToolEnabledState(entry.Key, newVal);
                if (masterToggle is not null)
                {
                    masterToggle.ToolTip = newVal ? $"Disable {entry.Key}" : $"Enable {entry.Key}";
                }
            }, isLight, accessibleName: $"Enable {entry.Key}");
            masterToggle.Margin = new Thickness(0, 0, 10, 0);
            masterToggle.ToolTip = enabled ? $"Disable {entry.Key}" : $"Enable {entry.Key}";
            right.Children.Add(masterToggle);
        }

        right.Children.Add(ModalChromeBuilder.CreateCircleIconButton(
            LucideIcons.CloseX, 12, 12, HandleCloseClick, isLight, tooltip: "Close"));

        Grid.SetColumn(right, 1);
        bar.Children.Add(right);
        return bar;
    }

    private void ApplyLiveToolEnabledState(string sectionKey, bool enabled)
    {
        foreach (var el in _disableableGroups)
        {
            el.Opacity = enabled ? 1.0 : 0.42;
            el.IsEnabled = enabled;
        }

        if (_activeHeaderIcon is not null)
        {
            _activeHeaderIcon.Opacity = enabled ? 1.0 : 0.45;
        }

        if (_sidebarItems.TryGetValue(sectionKey, out var sideItem))
        {
            sideItem.Opacity = enabled ? 1.0 : 0.78;
        }

        if (sectionKey == "Zoom" && _zoomBodyDesc is not null)
        {
            _zoomBodyDesc.Text = GetZoomDescription(enabled);
        }
    }

    private static string GetZoomDescription(bool enabled) => enabled
        ? "Magnifies the area around your cursor (1× to 3×).\nOpen Zoom from the menu to start magnifying."
        : "Magnifies the area around your cursor (1× to 3×).\nTurn on Zoom above to show it in the menu.";

    private void BuildSectionContent(bool isLight)
    {
        var entry = FindEntry(_activeSection);
        _headerHost.Child = BuildPaneHeader(entry, isLight);

        _contentHost.Children.Clear();
        _disableableGroups.Clear();
        _focusTargets.Clear();
        _zoomBodyDesc = null;

        var s = SettingsService.Current;

        switch (_activeSection)
        {
            case "Appearance":
                BuildAppearancePane(s, isLight);
                break;

            case "Screenshot":
                BuildScreenshotPane(s, isLight);
                break;

            case "Clipboard":
                BuildClipboardPane(s, isLight);
                break;

            case "Performance":
                BuildPerformancePane(s, isLight);
                break;

            case "Dropper":
                BuildDropperPane(s, isLight);
                break;

            case "Voice":
                BuildVoicePane(s, isLight);
                break;

            case "Record":
                BuildRecordPane(s, isLight);
                break;

            case "Zoom":
                BuildZoomPane(s, isLight);
                break;

            case "Lyrics":
                BuildLyricsPane(s, isLight);
                break;

            case "System":
                BuildSystemPane(s, isLight);
                break;
        }

        if (_pendingFocusSidebar)
        {
            _pendingFocusSidebar = false;
            if (KeyboardNavHelper.IsKeyboardMode && _sidebarItems.TryGetValue(_activeSection, out var sideRow))
            {
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => KeyboardNavHelper.FocusByKeyboard(sideRow));
            }
        }
        else if (_pendingFocusKey is string key)
        {
            _pendingFocusKey = null;
            if (KeyboardNavHelper.IsKeyboardMode && _focusTargets.TryGetValue(key, out var target))
            {
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => KeyboardNavHelper.FocusByKeyboard(target));
            }
        }
    }

    // -------------------------------------------------------------------------
    // Section Builders
    // -------------------------------------------------------------------------

    private void BuildAppearancePane(AppSettings s, bool isLight)
    {
        bool isSolid = string.Equals(s.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);

        if (!isSolid)
        {
            var surfaceRows = new List<UIElement>
            {
                BuildStyleRow(s, isLight),
                CreateContinuousSliderRow(
                    "Blur", "Clear", "Frosted", s.GlassBlur, 0.0, 1.0,
                    onDrag: v =>
                    {
                        s.GlassBlur = v;
                        GlassBackdrop.SetBlur(v);
                    },
                    onCommit: v =>
                    {
                        s.GlassBlur = v;
                        SaveAndNotify();
                    },
                    isLight)
            };
            AddGroup("Background", surfaceRows, isLight);
            AddGroup("Floating orb", BuildOrbGroupRows(s, isLight), isLight);
            return;
        }

        // Solid mode uses a live-contrast-safe Background group so dragging the color picker
        // across light/dark luminance never drops mouse capture.
        var surfaceGroup = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        var surfaceTitle = new TextBlock
        {
            Text = "Background",
            Foreground = GroupLabelBrush(isLight),
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(4, 0, 0, 6)
        };
        surfaceGroup.Children.Add(surfaceTitle);

        var styleSlot = new Border { Child = BuildStyleRow(s, isLight) };
        var div1 = CreateInsetDivider(isLight);
        var div2 = CreateInsetDivider(isLight);
        var opacitySlot = new Border { Child = BuildSolidOpacityRow(s, isLight) };

        var surfaceCard = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = CardSurfaceBrush(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1)
        };

        var cardStack = new StackPanel();
        cardStack.Children.Add(styleSlot);
        cardStack.Children.Add(div1);

        var colorRow = CreateSolidColorPickerContent(
            s.SolidColorHex,
            onCommitHex: hex =>
            {
                s.SolidColorHex = hex;
                SaveAndNotify();
                ApplyGlassTheme();
            },
            onContrastFlip: newLight =>
            {
                _renderedIsLight = newLight;
                _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(newLight);
                _sideBorder.Background = new SolidColorBrush(newLight
                    ? Color.FromArgb(0x0B, 0x11, 0x11, 0x16)
                    : Color.FromArgb(0x09, 0xFF, 0xFF, 0xFF));
                _sideBorder.BorderBrush = new SolidColorBrush(newLight
                    ? Color.FromArgb(0x1A, 0x11, 0x11, 0x16)
                    : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                Resources["ScrollThumbBrush"] = ModalChromeBuilder.ScrollThumb(newLight);
                Resources["ScrollThumbHoverBrush"] = ModalChromeBuilder.ScrollThumbHover(newLight);

                BuildSidebar(newLight);
                _headerHost.Child = BuildPaneHeader(FindEntry(_activeSection), newLight);

                surfaceTitle.Foreground = GroupLabelBrush(newLight);
                surfaceCard.Background = CardSurfaceBrush(newLight);
                surfaceCard.BorderBrush = ModalChromeBuilder.GlassCardRim(newLight);
                div1.Background = HairlineBrush(newLight);
                div2.Background = HairlineBrush(newLight);
                styleSlot.Child = BuildStyleRow(s, newLight);
                opacitySlot.Child = BuildSolidOpacityRow(s, newLight);

                // Rebuild the Floating orb group below Background to match the flipped contrast
                for (int i = _contentHost.Children.Count - 1; i >= 1; i--)
                {
                    _contentHost.Children.RemoveAt(i);
                }
                AddGroup("Floating orb", BuildOrbGroupRows(s, newLight), newLight);
            },
            isLight);

        cardStack.Children.Add(colorRow);
        cardStack.Children.Add(div2);
        cardStack.Children.Add(opacitySlot);

        surfaceCard.Child = cardStack;
        surfaceGroup.Children.Add(surfaceCard);
        _contentHost.Children.Add(surfaceGroup);

        AddGroup("Floating orb", BuildOrbGroupRows(s, isLight), isLight);
    }

    private UIElement BuildStyleRow(AppSettings s, bool isLight)
    {
        bool isSolid = string.Equals(s.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);
        return CreateSegmentedRow(
            "Style",
            ["Liquid Glass", "Solid"],
            isSolid ? "Solid" : "Liquid Glass",
            val =>
            {
                s.SurfaceStyle = val == "Solid" ? "Solid" : "Glass";
                if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = "Style";
                SaveAndNotify();
                ApplyGlassTheme();
            },
            isLight,
            fireImmediately: true,
            focusKey: "Style");
    }

    private UIElement BuildSolidOpacityRow(AppSettings s, bool isLight) =>
        CreateContinuousSliderRow(
            "Opacity", "20%", "100%", s.SolidOpacity, 0.20, 1.0,
            onDrag: v =>
            {
                s.SolidOpacity = v;
                _shell.Background = ModalChromeBuilder.ResolveShellSurface(s, IsLight);
            },
            onCommit: v =>
            {
                s.SolidOpacity = v;
                SaveAndNotify();
            },
            isLight);

    private List<UIElement> BuildOrbGroupRows(AppSettings s, bool isLight)
    {
        long lastIdleLiveTick = 0;
        return
        [
            CreateOrbColorRow(s, isLight),
            CreateContinuousSliderRow(
                "Idle opacity", "30%", "100%", s.IdleOpacity, 0.30, 1.0,
                onDrag: v =>
                {
                    s.IdleOpacity = v;
                    long now = Environment.TickCount64;
                    if (now - lastIdleLiveTick >= 33)
                    {
                        lastIdleLiveTick = now;
                        NotifyLiveWithoutSave();
                    }
                },
                onCommit: v =>
                {
                    s.IdleOpacity = v;
                    SaveAndNotify();
                },
                isLight),
            CreateToggleRow("Snap to edge", null, s.SnapToEdge, v =>
            {
                s.SnapToEdge = v;
                SaveAndNotify();
            }, isLight)
        ];
    }

    private void BuildScreenshotPane(AppSettings s, bool isLight)
    {
        bool enabled = s.Screenshot.Enabled;
        string curDisplay = s.Screenshot.DefaultType switch
        {
            "Fullscreen" => "Fullscreen",
            "Free Form" => "Freeform",
            "Full Page" => "Full page",
            _ => "Rectangle"
        };

        AddGroup("Capture",
        [
            CreateSegmentedRow(
                "Default mode",
                ["Rectangle", "Fullscreen", "Freeform", "Full page"],
                curDisplay,
                v =>
                {
                    s.Screenshot.DefaultType = v switch
                    {
                        "Freeform" => "Free Form",
                        "Full page" => "Full Page",
                        _ => v
                    };
                    SaveAndNotify();
                },
                isLight,
                compact: true),
            CreateToggleRow("Notifications", null, s.Screenshot.Notification, v =>
            {
                s.Screenshot.Notification = v;
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);

        AddGroup("Storage",
        [
            CreateActionRow("Save location", s.Screenshot.SaveLocation, "Change", false, false, () =>
            {
                var picked = PickFolder(s.Screenshot.SaveLocation);
                if (picked is not null)
                {
                    s.Screenshot.SaveLocation = picked;
                    SaveAndNotify();
                    BuildSectionContent(IsLight);
                }
            }, isLight, wrapDesc: true)
        ], isLight, disableable: true, isDisabled: !enabled);
    }

    private void BuildClipboardPane(AppSettings s, bool isLight)
    {
        bool enabled = s.Clipboard.Enabled;

        AddGroup("Behavior",
        [
            CreateToggleRow("Close after pasting", null, s.Clipboard.CloseAfterPaste, v =>
            {
                s.Clipboard.CloseAfterPaste = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Ask before pasting", null, s.Clipboard.SafePasteConfirmation, v =>
            {
                s.Clipboard.SafePasteConfirmation = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Keep after restart", null, s.Clipboard.KeepAfterShutdown, v =>
            {
                s.Clipboard.KeepAfterShutdown = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Notifications", null, s.Clipboard.Notification, v =>
            {
                s.Clipboard.Notification = v;
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);

        string curItems = s.Clipboard.HistoryLimit is 5 or 10 or 15 or 20
            ? s.Clipboard.HistoryLimit.ToString()
            : "10";
        string curSizeVal = s.Clipboard.MaxFileSizeMb <= 0 ? "0" : s.Clipboard.MaxFileSizeMb.ToString();
        string curSizeLbl = s.Clipboard.MaxFileSizeMb <= 0 ? "No limit" : $"{s.Clipboard.MaxFileSizeMb} MB";

        AddGroup("Limits",
        [
            CreateSegmentedRow("Max items", ["5", "10", "15", "20"], curItems, v =>
            {
                s.Clipboard.HistoryLimit = int.Parse(v);
                SaveAndNotify();
            }, isLight),
            CreateDropdownRow(
                "Max file size",
                curSizeLbl,
                108,
                [("0", "No limit"), ("5", "5 MB"), ("25", "25 MB"), ("100", "100 MB"), ("500", "500 MB")],
                curSizeVal,
                picked =>
                {
                    s.Clipboard.MaxFileSizeMb = int.Parse(picked);
                    if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = "Clipboard.MaxFileSize";
                    SaveAndNotify();
                    BuildSectionContent(IsLight);
                },
                isLight,
                focusKey: "Clipboard.MaxFileSize")
        ], isLight, disableable: true, isDisabled: !enabled);

        // Storage cleanup stays enabled even when the tool is off.
        AddGroup("Storage",
        [
            CreateActionRow("Clipboard history", null, "Clear", isPrimary: false, isDestructive: true, () =>
            {
                _onClearClipboard?.Invoke();
                GlassToastWindow.ShowIfEnabled(s, s.Clipboard.Notification, "Clipboard cleared");
            }, isLight)
        ], isLight);
    }

    private void BuildPerformancePane(AppSettings s, bool isLight)
    {
        bool enabled = s.Performance.Enabled;
        string curRate = s.Performance.RefreshIntervalSec <= 0 ? "0.5s" : $"{s.Performance.RefreshIntervalSec}s";
        string curUnit = s.Performance.InternetSpeedUnit is "MBps" or "MB/s" ? "MBps" : "Mbps";

        AddGroup("Monitor",
        [
            CreateSegmentedRow("Refresh rate", ["0.5s", "1s", "2s", "5s"], curRate, v =>
            {
                s.Performance.RefreshIntervalSec = v == "0.5s" ? 0 : int.Parse(v.TrimEnd('s'));
                SaveAndNotify();
            }, isLight),
            CreateSegmentedRow("Speed unit", ["Mbps", "MBps"], curUnit, v =>
            {
                s.Performance.InternetSpeedUnit = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Latency", null, s.Performance.AutoPing, v =>
            {
                s.Performance.AutoPing = v;
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);

        AddGroup("Display",
        [
            CreateToggleRow("CPU", null, s.Performance.ShowProcessor, v =>
            {
                s.Performance.ShowProcessor = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Memory", null, s.Performance.ShowMemory, v =>
            {
                s.Performance.ShowMemory = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Network", null, s.Performance.ShowInternet, v =>
            {
                s.Performance.ShowInternet = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Top apps", null, s.Performance.ShowTopApplication, v =>
            {
                s.Performance.ShowTopApplication = v;
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);
    }

    private void BuildDropperPane(AppSettings s, bool isLight)
    {
        bool enabled = s.Dropper.Enabled;

        AddGroup("Behavior",
        [
            CreateToggleRow("Open on drag", "Show Dropper when dragging files", s.Dropper.DragDetector, v =>
            {
                s.Dropper.DragDetector = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Keep after restart", null, s.Dropper.KeepAfterShutdown, v =>
            {
                s.Dropper.KeepAfterShutdown = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Notifications", null, s.Dropper.Notification, v =>
            {
                s.Dropper.Notification = v;
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);

        string curSizeVal = s.Dropper.MaxFileSizeMb <= 0 ? "0" : s.Dropper.MaxFileSizeMb.ToString();
        string curSizeLbl = s.Dropper.MaxFileSizeMb <= 0 ? "No limit" : $"{s.Dropper.MaxFileSizeMb} MB";
        string curMaxFiles = s.Dropper.MaxHeldFiles is 1 or 3 or 5 or 8
            ? s.Dropper.MaxHeldFiles.ToString()
            : "5";

        AddGroup("Limits",
        [
            CreateDropdownRow(
                "Max file size",
                curSizeLbl,
                108,
                [("1", "1 MB"), ("5", "5 MB"), ("10", "10 MB"), ("25", "25 MB"), ("100", "100 MB"), ("0", "No limit")],
                curSizeVal,
                picked =>
                {
                    s.Dropper.MaxFileSizeMb = int.Parse(picked);
                    if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = "Dropper.MaxFileSize";
                    SaveAndNotify();
                    BuildSectionContent(IsLight);
                },
                isLight,
                focusKey: "Dropper.MaxFileSize"),
            CreateSegmentedRow("Max files", ["1", "3", "5", "8"], curMaxFiles, v =>
            {
                s.Dropper.MaxHeldFiles = int.Parse(v);
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);

        // Storage cleanup stays enabled even when the tool is off.
        AddGroup("Storage",
        [
            CreateActionRow("Saved files", "Unpinned items only", "Clear", isPrimary: false, isDestructive: true, () =>
            {
                _onClearDropper?.Invoke();
                GlassToastWindow.ShowIfEnabled(s, s.Dropper.Notification, "Dropper cleared");
            }, isLight)
        ], isLight);
    }

    private void BuildVoicePane(AppSettings s, bool isLight)
    {
        bool enabled = s.VoiceToText.Enabled;
        string activeLangVal = s.VoiceToText.Language switch
        {
            var l when string.Equals(l, "Indonesia", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(l, "Indonesian", StringComparison.OrdinalIgnoreCase) => "Indonesia",
            var l when string.Equals(l, "English", StringComparison.OrdinalIgnoreCase) => "English",
            _ => "Auto"
        };
        string curLangDisplay = activeLangVal switch
        {
            "Indonesia" => "Indonesian",
            "English" => "English",
            _ => "Auto"
        };

        var micOptions = new List<(string Value, string Label)>
        {
            (WhisperVoiceService.AllActiveDevicesKey, "All active")
        };
        foreach (var mic in WhisperVoiceService.GetMicrophones())
        {
            micOptions.Add((mic, mic));
        }
        string activeMic = WhisperVoiceService.IsAllActiveSelection(s.VoiceToText.MicrophoneDevice)
            ? WhisperVoiceService.AllActiveDevicesKey
            : s.VoiceToText.MicrophoneDevice;
        string displayMic = WhisperVoiceService.IsAllActiveSelection(activeMic)
            ? "All active"
            : activeMic;

        string curModelDisplay = WhisperVoiceService.GetModelInfo(s.VoiceToText.ModelQuality).QualityKey;

        AddGroup("Input",
        [
            CreateDropdownRow(
                "Language",
                curLangDisplay,
                184,
                [("Auto", "Auto"), ("Indonesia", "Indonesian"), ("English", "English")],
                activeLangVal,
                picked =>
                {
                    s.VoiceToText.Language = picked;
                    if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = "Voice.Language";
                    SaveAndNotify();
                    BuildSectionContent(IsLight);
                },
                isLight,
                focusKey: "Voice.Language"),
            CreateDropdownRow(
                "Model",
                curModelDisplay,
                184,
                [("Fast", "Fast (~60 MB)"), ("Balanced", "Balanced (~190 MB)"), ("Accurate", "Accurate (~574 MB)")],
                curModelDisplay,
                picked =>
                {
                    if (_whisperDownloading) return;
                    s.VoiceToText.ModelQuality = picked;
                    if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = "Voice.Model";
                    SaveAndNotify();
                    BuildSectionContent(IsLight);
                },
                isLight,
                focusKey: "Voice.Model"),
            CreateDropdownRow(
                "Microphone",
                displayMic,
                184,
                micOptions,
                activeMic,
                picked =>
                {
                    s.VoiceToText.MicrophoneDevice = picked;
                    if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = "Voice.Microphone";
                    SaveAndNotify();
                    BuildSectionContent(IsLight);
                },
                isLight,
                focusKey: "Voice.Microphone")
        ], isLight, disableable: true, isDisabled: !enabled);

        var modelInfo = WhisperVoiceService.GetModelInfo(s.VoiceToText.ModelQuality);
        string modelPath = WhisperVoiceService.GetModelPath(s.VoiceToText.ModelQuality);
        bool modelInstalled = WhisperVoiceService.IsModelInstalled(s.VoiceToText.ModelQuality);
        _whisperDescTb = null;
        _whisperBtnPctTb = null;

        UIElement storageRow;
        if (_whisperDownloading)
        {
            var grid = CreateRowShell(10);
            var labels = CreateLabelStack("Offline model", $"Downloading… {_whisperProgressPct}%", isLight);
            if (labels.Children.Count > 1 && labels.Children[1] is TextBlock descTb)
            {
                _whisperDescTb = descTb;
            }
            Grid.SetColumn(labels, 0);
            grid.Children.Add(labels);

            var busyPill = ModalChromeBuilder.CreateDownloadingCancelPill(
                isLight,
                onCancel: () => _whisperDownloadCts?.Cancel(),
                out var btnPctTb,
                height: 28,
                idleLabel: $"{_whisperProgressPct}%",
                fixedWidth: 82);
            _whisperBtnPctTb = btnPctTb;
            Grid.SetColumn(busyPill, 1);
            grid.Children.Add(busyPill);
            storageRow = grid;
        }
        else
        {
            string modelDesc;
            if (modelInstalled)
            {
                string sizeText = $"{new FileInfo(modelPath).Length / (1024.0 * 1024.0):0} MB";
                modelDesc = WhisperVoiceService.LastLoadedBackendLabel is string backend
                    ? $"{sizeText} · {backend}"
                    : sizeText;
            }
            else
            {
                modelDesc = modelInfo.EstimatedSizeLabel;
            }

            storageRow = CreateActionRow(
                "Offline model",
                modelDesc,
                modelInstalled ? "Remove" : "Download",
                isPrimary: !modelInstalled,
                isDestructive: modelInstalled,
                () =>
                {
                    if (_whisperDownloading) return;
                    if (modelInstalled)
                    {
                        WhisperVoiceService.DeleteModel(s.VoiceToText.ModelQuality);
                        BuildSectionContent(IsLight);
                    }
                    else
                    {
                        _ = DownloadWhisperModelInSettingsAsync(s.VoiceToText.ModelQuality);
                    }
                },
                isLight);
        }

        // Storage management stays enabled even when Voice is off.
        AddGroup("Storage", [storageRow], isLight);
    }

    private void BuildRecordPane(AppSettings s, bool isLight)
    {
        bool enabled = s.ScreenRecord.Enabled;
        string curFpsDisplay = s.ScreenRecord.FpsMode switch
        {
            "30" => "30",
            "60" => "60",
            _ => "Auto"
        };

        AddGroup("Video",
        [
            CreateSegmentedRow("Frame rate", ["Auto", "30", "60"], curFpsDisplay, v =>
            {
                s.ScreenRecord.FpsMode = v == "Auto" ? "Device Default" : v;
                SaveAndNotify();
            }, isLight),
            CreateSegmentedRow("Quality", ["Low", "Medium", "High"], s.ScreenRecord.CompressionQuality, v =>
            {
                s.ScreenRecord.CompressionQuality = v;
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);

        AddGroup("Audio",
        [
            CreateToggleRow("System audio", null, s.ScreenRecord.RecordSystemAudio, v =>
            {
                s.ScreenRecord.RecordSystemAudio = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Microphone", null, s.ScreenRecord.RecordMicrophone, v =>
            {
                s.ScreenRecord.RecordMicrophone = v;
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);

        AddGroup("Output",
        [
            CreateActionRow("Save location", s.ScreenRecord.SaveLocation, "Change", false, false, () =>
            {
                var picked = PickFolder(s.ScreenRecord.SaveLocation);
                if (picked is not null)
                {
                    s.ScreenRecord.SaveLocation = picked;
                    SaveAndNotify();
                    BuildSectionContent(IsLight);
                }
            }, isLight, wrapDesc: true),
            CreateToggleRow("Notifications", null, s.ScreenRecord.Notification, v =>
            {
                s.ScreenRecord.Notification = v;
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);
    }

    private void BuildZoomPane(AppSettings s, bool isLight)
    {
        bool enabled = s.Zoom.Enabled;
        var infoStack = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };
        infoStack.Children.Add(new TextBlock
        {
            Text = "Cursor magnifier",
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 12,
            FontWeight = FontWeights.Medium
        });
        _zoomBodyDesc = new TextBlock
        {
            Text = GetZoomDescription(enabled),
            Foreground = ModalChromeBuilder.TextMuted(isLight),
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16,
            Margin = new Thickness(0, 4, 0, 0)
        };
        infoStack.Children.Add(_zoomBodyDesc);

        AddGroup("Magnifier", [infoStack], isLight);
    }

    private void BuildLyricsPane(AppSettings s, bool isLight)
    {
        bool enabled = s.Lyrics.Enabled;

        AddGroup("Display",
        [
            CreateToggleRow("Lyrics", null, s.Lyrics.DisplayLyrics, v =>
            {
                s.Lyrics.DisplayLyrics = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Album art", null, s.Lyrics.DisplayIcons, v =>
            {
                s.Lyrics.DisplayIcons = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Artist", null, s.Lyrics.DisplayArtist, v =>
            {
                s.Lyrics.DisplayArtist = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Progress bar", null, s.Lyrics.DisplaySlider, v =>
            {
                s.Lyrics.DisplaySlider = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Timestamps", null, s.Lyrics.DisplayAudioLength, v =>
            {
                s.Lyrics.DisplayAudioLength = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Playback controls", null, s.Lyrics.DisplayPlaybackControls, v =>
            {
                s.Lyrics.DisplayPlaybackControls = v;
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);

        AddGroup("Window",
        [
            CreateToggleRow("Click-through", "Lock position and ignore mouse clicks", s.Lyrics.LockPositionClickThrough, v =>
            {
                s.Lyrics.LockPositionClickThrough = v;
                SaveAndNotify();
            }, isLight)
        ], isLight, disableable: true, isDisabled: !enabled);

        // Cache cleanup stays enabled even when Lyrics is off.
        AddGroup("Storage",
        [
            CreateActionRow("Lyrics cache", null, "Clear", isPrimary: false, isDestructive: true, () =>
            {
                try
                {
                    if (Directory.Exists(AppPaths.LyricsCacheDir))
                    {
                        foreach (var f in Directory.EnumerateFiles(AppPaths.LyricsCacheDir))
                            File.Delete(f);
                    }
                    GlassToastWindow.ShowIfEnabled(s, s.MasterNotifications, "Lyrics cache cleared");
                }
                catch { }
            }, isLight)
        ], isLight);
    }

    private void BuildSystemPane(AppSettings s, bool isLight)
    {
        AddGroup("General",
        [
            CreateToggleRow("Show floating orb", "Keep Orby running when hidden", s.EnableOrby, v =>
            {
                s.EnableOrby = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Notifications", null, s.MasterNotifications, v =>
            {
                s.MasterNotifications = v;
                SaveAndNotify();
            }, isLight),
            CreateToggleRow("Start with Windows", null, s.AutoStart, v =>
            {
                s.AutoStart = v;
                ApplyStartupRegistry(v);
                SaveAndNotify();
            }, isLight)
        ], isLight);

        AddGroup("About",
        [
            CreateInfoRow("Version", "0.1.0", isLight),
            CreateActionRow("Data folder", AppPaths.RootDir, "Open", isPrimary: false, isDestructive: false, () =>
            {
                try
                {
                    Directory.CreateDirectory(AppPaths.RootDir);
                    Process.Start(new ProcessStartInfo(AppPaths.RootDir) { UseShellExecute = true });
                }
                catch { }
            }, isLight, descTooltip: AppPaths.RootDir, wrapDesc: true)
        ], isLight);

        AddGroup(null,
        [
            CreateActionRow("Reset settings", null, "Reset", isPrimary: false, isDestructive: false, () =>
            {
                SettingsService.ResetToDefault();
                var fresh = SettingsService.Current;
                _registry.SetEnabled(FeatureId.Screenshot, fresh.Screenshot.Enabled);
                _registry.SetEnabled(FeatureId.Clipboard, fresh.Clipboard.Enabled);
                _registry.SetEnabled(FeatureId.Performance, fresh.Performance.Enabled);
                _registry.SetEnabled(FeatureId.Dropper, fresh.Dropper.Enabled);
                _registry.SetEnabled(FeatureId.VoiceToText, fresh.VoiceToText.Enabled);
                _registry.SetEnabled(FeatureId.ScreenRecord, fresh.ScreenRecord.Enabled);
                _registry.SetEnabled(FeatureId.Zoom, fresh.Zoom.Enabled);
                _registry.SetEnabled(FeatureId.Lyrics, fresh.Lyrics.Enabled);
                ApplyStartupRegistry(fresh.AutoStart);
                _onSettingsChanged();
                ApplyGlassTheme();
            }, isLight),
            CreateActionRow("Quit Orby", null, "Quit", isPrimary: false, isDestructive: true, _onExitApp, isLight)
        ], isLight);
    }

    // -------------------------------------------------------------------------
    // Grouped Card & Row Primitives
    // -------------------------------------------------------------------------

    private void AddGroup(
        string? title,
        IReadOnlyList<UIElement> rows,
        bool isLight,
        bool disableable = false,
        bool isDisabled = false)
    {
        var group = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 14),
            Opacity = isDisabled ? 0.42 : 1.0,
            IsEnabled = !isDisabled
        };

        if (!string.IsNullOrWhiteSpace(title))
        {
            group.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = GroupLabelBrush(isLight),
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(4, 0, 0, 6)
            });
        }

        var stack = new StackPanel();
        for (int i = 0; i < rows.Count; i++)
        {
            if (i > 0) stack.Children.Add(CreateInsetDivider(isLight));
            stack.Children.Add(rows[i]);
        }

        group.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = CardSurfaceBrush(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Child = stack
        });

        if (disableable) _disableableGroups.Add(group);
        _contentHost.Children.Add(group);
    }

    private static Border CreateInsetDivider(bool isLight) => new()
    {
        Height = 1,
        Margin = new Thickness(14, 0, 14, 0),
        Background = HairlineBrush(isLight)
    };

    private static Grid CreateRowShell(double vPad = 11)
    {
        var grid = new Grid { Margin = new Thickness(14, vPad, 14, vPad) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return grid;
    }

    private static StackPanel CreateLabelStack(string title, string? desc, bool isLight, string? descTooltip = null, bool wrapDesc = false)
    {
        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0)
        };
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 12,
            FontWeight = FontWeights.Medium
        });
        if (!string.IsNullOrWhiteSpace(desc))
        {
            stack.Children.Add(new TextBlock
            {
                Text = desc,
                Foreground = ModalChromeBuilder.TextMuted(isLight),
                FontSize = 10.5,
                TextWrapping = wrapDesc ? TextWrapping.Wrap : TextWrapping.NoWrap,
                TextTrimming = wrapDesc ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                ToolTip = descTooltip ?? desc,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }
        return stack;
    }

    private static Border CreateToggleSwitch(bool initialValue, Action<bool> onChanged, bool isLight, string? accessibleName = null)
    {
        bool currentVal = initialValue;
        var knobSlide = new TranslateTransform(currentVal ? 16 : 0, 0);
        var knob = new Ellipse
        {
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = knobSlide,
            Fill = currentVal ? ModalChromeBuilder.AccentText(isLight) : ModalChromeBuilder.TextPrimary(isLight)
        };

        var sw = new Border
        {
            Width = 36,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(2),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Background = currentVal
                ? ModalChromeBuilder.AccentFill(isLight)
                : ModalChromeBuilder.SurfaceHover(isLight),
            Child = knob
        };

        void Toggle()
        {
            currentVal = !currentVal;
            sw.Background = currentVal
                ? ModalChromeBuilder.AccentFill(isLight)
                : ModalChromeBuilder.SurfaceHover(isLight);
            knob.Fill = currentVal
                ? ModalChromeBuilder.AccentText(isLight)
                : ModalChromeBuilder.TextPrimary(isLight);

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            knobSlide.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(currentVal ? 16 : 0, TimeSpan.FromMilliseconds(155)) { EasingFunction = ease });

            onChanged(currentVal);
        }

        sw.MouseLeftButtonDown += (_, e) => e.Handled = true;
        sw.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Toggle();
        };
        KeyboardNavHelper.MakeInteractive(sw, Toggle, isLight, accessibleName: accessibleName, cornerRadius: 10, outset: 1.5);

        return sw;
    }

    private static UIElement CreateToggleRow(string title, string? desc, bool value, Action<bool> onChanged, bool isLight)
    {
        var grid = CreateRowShell(string.IsNullOrWhiteSpace(desc) ? 11 : 10);
        var labels = CreateLabelStack(title, desc, isLight);
        Grid.SetColumn(labels, 0);
        grid.Children.Add(labels);

        var sw = CreateToggleSwitch(value, onChanged, isLight, accessibleName: title);
        Grid.SetColumn(sw, 1);
        grid.Children.Add(sw);
        return grid;
    }

    private UIElement CreateSegmentedRow(
        string title,
        string[] options,
        string active,
        Action<string> onSelect,
        bool isLight,
        bool fireImmediately = true,
        bool compact = false,
        string? focusKey = null)
    {
        var grid = CreateRowShell(8);
        var labels = CreateLabelStack(title, null, isLight);
        Grid.SetColumn(labels, 0);
        grid.Children.Add(labels);

        var seg = ModalChromeBuilder.CreateSegmentedControl(
            options, active, onSelect, isLight, fireImmediately: fireImmediately, compact: compact);
        if (focusKey is not null) _focusTargets[focusKey] = seg;
        Grid.SetColumn(seg, 1);
        grid.Children.Add(seg);
        return grid;
    }

    private UIElement CreateDropdownRow(
        string title,
        string displayText,
        double chipWidth,
        IReadOnlyList<(string Value, string Label)> options,
        string activeValue,
        Action<string> onPicked,
        bool isLight,
        string? focusKey = null)
    {
        var grid = CreateRowShell(8);
        var labels = CreateLabelStack(title, null, isLight);
        Grid.SetColumn(labels, 0);
        grid.Children.Add(labels);

        var chip = ModalChromeBuilder.CreatePillDropdownChip(
            displayText, chipWidth, options, activeValue, onPicked, isLight, tooltip: title, leftAlign: true);
        if (focusKey is not null) _focusTargets[focusKey] = chip;
        Grid.SetColumn(chip, 1);
        grid.Children.Add(chip);
        return grid;
    }

    private static UIElement CreateActionRow(
        string title,
        string? desc,
        string btnText,
        bool isPrimary,
        bool isDestructive,
        Action onClick,
        bool isLight,
        string? descTooltip = null,
        bool isDisabled = false,
        bool wrapDesc = false)
    {
        var grid = CreateRowShell(string.IsNullOrWhiteSpace(desc) ? 9 : 10);
        var labels = CreateLabelStack(title, desc, isLight, descTooltip, wrapDesc);
        Grid.SetColumn(labels, 0);
        grid.Children.Add(labels);

        var btn = ModalChromeBuilder.CreatePillButton(btnText, isPrimary, onClick, isLight, isDestructive: isDestructive, height: 28);
        if (isDisabled)
        {
            btn.Opacity = 0.6;
            btn.IsEnabled = false;
            btn.Cursor = Cursors.Arrow;
        }
        Grid.SetColumn(btn, 1);
        grid.Children.Add(btn);
        return grid;
    }

    private static UIElement CreateInfoRow(string title, string valueText, bool isLight)
    {
        var grid = CreateRowShell(11);
        var labels = CreateLabelStack(title, null, isLight);
        Grid.SetColumn(labels, 0);
        grid.Children.Add(labels);

        var valTb = new TextBlock
        {
            Text = valueText,
            Foreground = ModalChromeBuilder.TextMuted(isLight),
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(valTb, 1);
        grid.Children.Add(valTb);
        return grid;
    }

    private UIElement CreateOrbColorRow(AppSettings s, bool isLight)
    {
        string activeHex = string.IsNullOrWhiteSpace(s.OrbColorHex) ? "#FFFFFF" : s.OrbColorHex.ToUpperInvariant();
        var grid = CreateRowShell(9);

        var labels = CreateLabelStack("Color", null, isLight);
        Grid.SetColumn(labels, 0);
        grid.Children.Add(labels);

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        var swatches = new List<(Border Swatch, string Hex, Color Color)>();
        bool updatingHex = false;

        var hexBox = new TextBox
        {
            Text = activeHex,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            CaretBrush = ModalChromeBuilder.TextPrimary(isLight),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        void ApplyRingSelection(string selectedHex)
        {
            foreach (var (sw, swHex, col) in swatches)
            {
                bool isSel = string.Equals(swHex, selectedHex, StringComparison.OrdinalIgnoreCase);
                if (isSel)
                {
                    bool veryBright = ThemeHelper.IsLightColor(col) && col.R > 220 && col.G > 220 && col.B > 220;
                    sw.BorderBrush = veryBright
                        ? new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA))
                        : ModalChromeBuilder.AccentFill(isLight);
                    sw.BorderThickness = new Thickness(2);
                }
                else
                {
                    sw.BorderBrush = ModalChromeBuilder.GlassCardRim(isLight);
                    sw.BorderThickness = new Thickness(1);
                }
            }
        }

        void SelectOrbHex(string rawHex, bool syncBox)
        {
            string normalized = rawHex.Trim().ToUpperInvariant();
            if (!normalized.StartsWith('#')) normalized = "#" + normalized;
            if (normalized.Length != 7) return;
            try
            {
                if (ColorConverter.ConvertFromString(normalized) is not Color) return;
            }
            catch { return; }

            s.OrbColorHex = normalized;
            ApplyRingSelection(normalized);
            if (syncBox)
            {
                updatingHex = true;
                hexBox.Text = normalized;
                updatingHex = false;
            }
            SaveAndNotify();
        }

        foreach (var (name, hex) in OrbColorPresets)
        {
            var col = ThemeHelper.ParseHexColor(hex, Colors.White);
            var sw = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, 7, 0),
                Background = new SolidColorBrush(col),
                Cursor = Cursors.Hand,
                ToolTip = $"{name} ({hex})"
            };
            string picked = hex;
            sw.MouseLeftButtonDown += (_, e) => e.Handled = true;
            sw.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                SelectOrbHex(picked, syncBox: true);
            };
            KeyboardNavHelper.MakeInteractive(sw, () => SelectOrbHex(picked, syncBox: true), isLight, accessibleName: $"{name} orb color", cornerRadius: 10, outset: 1.5);
            swatches.Add((sw, hex, col));
            controls.Children.Add(sw);
        }

        ApplyRingSelection(activeHex);

        hexBox.TextChanged += (_, _) =>
        {
            if (updatingHex) return;
            string raw = hexBox.Text.Trim();
            if (!raw.StartsWith('#')) raw = "#" + raw;
            if (raw.Length == 7) SelectOrbHex(raw, syncBox: false);
        };
        hexBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                SelectOrbHex(hexBox.Text, syncBox: true);
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        };
        hexBox.LostFocus += (_, _) =>
        {
            string normalized = (s.OrbColorHex ?? "#FFFFFF").ToUpperInvariant();
            updatingHex = true;
            hexBox.Text = normalized;
            updatingHex = false;
        };

        var hexPill = new Border
        {
            Width = 74,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(3, 0, 0, 0),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 0, 4, 0),
            Child = hexBox
        };
        controls.Children.Add(hexPill);

        Grid.SetColumn(controls, 1);
        grid.Children.Add(controls);
        return grid;
    }

    private static UIElement CreateContinuousSliderRow(
        string title,
        string leftLabel,
        string rightLabel,
        double current,
        double min,
        double max,
        Action<double> onDrag,
        Action<double> onCommit,
        bool isLight)
    {
        double value = Math.Clamp(current, min, max);
        double ToNorm(double v) => max > min ? Math.Clamp((v - min) / (max - min), 0.0, 1.0) : 0.0;
        double FromNorm(double n) => min + Math.Clamp(n, 0.0, 1.0) * (max - min);

        var stack = new StackPanel { Margin = new Thickness(14, 11, 14, 10) };

        var valueTb = new TextBlock
        {
            Text = $"{(int)Math.Round(value * 100)}%",
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var top = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 12,
            FontWeight = FontWeights.Medium
        });
        top.Children.Add(valueTb);
        stack.Children.Add(top);

        var trackArea = new Grid
        {
            Height = 18,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Margin = new Thickness(0, 0, 0, 4)
        };

        var trackBg = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = ModalChromeBuilder.SliderTrack(isLight),
            VerticalAlignment = VerticalAlignment.Center
        };

        var trackFill = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = ModalChromeBuilder.AccentFill(isLight),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };

        var thumb = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = ModalChromeBuilder.AccentFill(isLight),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };

        void UpdateVisual(double v)
        {
            double w = trackArea.ActualWidth;
            if (w <= 14) return;
            double usable = w - 14;
            double x = usable * ToNorm(v);
            thumb.Margin = new Thickness(x, 0, 0, 0);
            trackFill.Width = Math.Max(4, x + 7);
            valueTb.Text = $"{(int)Math.Round(v * 100)}%";
        }

        trackArea.Loaded += (_, _) => UpdateVisual(value);
        trackArea.SizeChanged += (_, _) => UpdateVisual(value);

        bool dragging = false;
        void ApplyPointer(MouseEventArgs e)
        {
            double w = trackArea.ActualWidth;
            if (w <= 14) return;
            double x = e.GetPosition(trackArea).X - 7;
            double norm = Math.Clamp(x / (w - 14), 0.0, 1.0);
            value = FromNorm(norm);
            UpdateVisual(value);
            onDrag(value);
        }

        trackArea.MouseLeftButtonDown += (_, e) =>
        {
            dragging = true;
            trackArea.CaptureMouse();
            ApplyPointer(e);
            e.Handled = true;
        };
        trackArea.MouseMove += (_, e) =>
        {
            if (dragging) ApplyPointer(e);
        };
        trackArea.MouseLeftButtonUp += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            trackArea.ReleaseMouseCapture();
            onCommit(value);
            e.Handled = true;
        };

        KeyboardNavHelper.AttachFocusRing(trackArea, isLight, cornerRadius: 9, outset: 1.5, accessibleName: title);
        trackArea.KeyDown += (_, e) =>
        {
            if (e.Handled) return;
            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 0.01 : 0.05;
            double next = value;
            if (e.Key == Key.Left) next = Math.Max(min, value - step);
            else if (e.Key == Key.Right) next = Math.Min(max, value + step);
            else if (e.Key == Key.Home) next = min;
            else if (e.Key == Key.End) next = max;
            else return;

            e.Handled = true;
            if (Math.Abs(next - value) < 1e-6) return;
            value = next;
            UpdateVisual(value);
            onDrag(value);
            onCommit(value);
        };

        trackArea.Children.Add(trackBg);
        trackArea.Children.Add(trackFill);
        trackArea.Children.Add(thumb);
        stack.Children.Add(trackArea);

        var lblGrid = new Grid();
        lblGrid.Children.Add(new TextBlock
        {
            Text = leftLabel,
            FontSize = 9.5,
            Foreground = GroupLabelBrush(isLight),
            HorizontalAlignment = HorizontalAlignment.Left
        });
        lblGrid.Children.Add(new TextBlock
        {
            Text = rightLabel,
            FontSize = 9.5,
            Foreground = GroupLabelBrush(isLight),
            HorizontalAlignment = HorizontalAlignment.Right
        });
        stack.Children.Add(lblGrid);

        return stack;
    }

    private UIElement CreateSolidColorPickerContent(
        string currentHex,
        Action<string> onCommitHex,
        Action<bool> onContrastFlip,
        bool isLight)
    {
        string[] swatches = ["#18181D", "#1E2430", "#131B2E", "#14241E", "#2B151E", "#F4F5F8", "#EFEAE2", "#DCE8F8"];
        var startColor = ThemeHelper.ParseHexColor(currentHex);
        var (hue, sat, val) = ThemeHelper.RgbToHsv(startColor);

        var stack = new StackPanel { Margin = new Thickness(14, 11, 14, 12) };
        var top = new Grid { Margin = new Thickness(0, 0, 0, 9) };
        var titleTb = new TextBlock
        {
            Text = "Color",
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };
        top.Children.Add(titleTb);

        var rightTop = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        var previewDot = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(startColor),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        rightTop.Children.Add(previewDot);

        var hexBox = new TextBox
        {
            Text = currentHex.ToUpperInvariant(),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            CaretBrush = ModalChromeBuilder.TextPrimary(isLight),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        var hexWrap = new Border
        {
            Width = 76,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 0, 4, 0),
            Child = hexBox
        };
        rightTop.Children.Add(hexWrap);
        top.Children.Add(rightTop);
        stack.Children.Add(top);

        var svBase = new Border { Background = new SolidColorBrush(ThemeHelper.HsvToRgb(hue, 1, 1)) };
        var svWhiteGrad = new Border
        {
            Background = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), new Point(0, 0.5), new Point(1, 0.5))
        };
        var svBlackGrad = new Border
        {
            Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, new Point(0.5, 0), new Point(0.5, 1))
        };
        var svReticle = new Ellipse
        {
            Width = 14,
            Height = 14,
            Stroke = ThemeHelper.IsLightColor(startColor)
                ? new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x16))
                : Brushes.White,
            StrokeThickness = 2,
            Fill = new SolidColorBrush(startColor),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        };

        var svGrid = new Grid { Height = 100, Cursor = Cursors.Cross };
        svGrid.Children.Add(svBase);
        svGrid.Children.Add(svWhiteGrad);
        svGrid.Children.Add(svBlackGrad);
        svGrid.Children.Add(svReticle);

        var svClip = new Border
        {
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 8),
            Child = svGrid
        };
        svClip.SizeChanged += (_, _) =>
        {
            if (svClip.ActualWidth > 0 && svClip.ActualHeight > 0)
            {
                svClip.Clip = new RectangleGeometry(new Rect(0, 0, svClip.ActualWidth, svClip.ActualHeight), 8, 8);
            }
        };

        var hueGradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            [
                new GradientStop(Color.FromRgb(255, 0, 0), 0.00),
                new GradientStop(Color.FromRgb(255, 255, 0), 0.167),
                new GradientStop(Color.FromRgb(0, 255, 0), 0.333),
                new GradientStop(Color.FromRgb(0, 255, 255), 0.500),
                new GradientStop(Color.FromRgb(0, 0, 255), 0.667),
                new GradientStop(Color.FromRgb(255, 0, 255), 0.833),
                new GradientStop(Color.FromRgb(255, 0, 0), 1.00)
            ]
        };

        var hueThumb = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = Brushes.White,
            Stroke = new SolidColorBrush(Color.FromArgb(0x66, 0x00, 0x00, 0x00)),
            StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        var hueGrid = new Grid
        {
            Height = 16,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Margin = new Thickness(0, 0, 0, 10)
        };
        hueGrid.Children.Add(new Border
        {
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = hueGradient,
            VerticalAlignment = VerticalAlignment.Center
        });
        hueGrid.Children.Add(hueThumb);

        var swatchBorders = new List<(Border Swatch, string Hex)>();
        bool updatingHex = false;

        void UpdateBrushes(bool light)
        {
            titleTb.Foreground = ModalChromeBuilder.TextPrimary(light);
            previewDot.BorderBrush = ModalChromeBuilder.GlassCardRim(light);
            hexBox.Foreground = ModalChromeBuilder.TextPrimary(light);
            hexBox.CaretBrush = ModalChromeBuilder.TextPrimary(light);
            hexWrap.Background = ModalChromeBuilder.SurfaceRow(light);
            hexWrap.BorderBrush = ModalChromeBuilder.GlassCardRim(light);
            svClip.BorderBrush = ModalChromeBuilder.GlassCardRim(light);

            string activeHex = SettingsService.Current.SolidColorHex;
            foreach (var (swBorder, swHex) in swatchBorders)
            {
                bool isSel = string.Equals(swHex, activeHex, StringComparison.OrdinalIgnoreCase);
                swBorder.BorderBrush = isSel ? ModalChromeBuilder.AccentFill(light) : ModalChromeBuilder.GlassCardRim(light);
                swBorder.BorderThickness = new Thickness(isSel ? 2 : 1);
                KeyboardNavHelper.UpdateRingTheme(swBorder, light);
            }
            KeyboardNavHelper.UpdateRingTheme(svClip, light);
            KeyboardNavHelper.UpdateRingTheme(hueGrid, light);
        }

        void SyncVisuals(bool liveApply, bool syncHexBox = true)
        {
            var picked = ThemeHelper.HsvToRgb(hue, sat, val);
            string hex = ThemeHelper.ToHex(picked);

            svBase.Background = new SolidColorBrush(ThemeHelper.HsvToRgb(hue, 1, 1));
            svReticle.Fill = new SolidColorBrush(picked);
            svReticle.Stroke = ThemeHelper.IsLightColor(picked)
                ? new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x16))
                : Brushes.White;
            previewDot.Background = new SolidColorBrush(picked);

            if (syncHexBox)
            {
                updatingHex = true;
                hexBox.Text = hex;
                updatingHex = false;
            }

            if (svGrid.ActualWidth > 14 && svGrid.ActualHeight > 14)
            {
                double rx = Math.Clamp(sat * svGrid.ActualWidth - 7, 0, svGrid.ActualWidth - 14);
                double ry = Math.Clamp((1 - val) * svGrid.ActualHeight - 7, 0, svGrid.ActualHeight - 14);
                svReticle.Margin = new Thickness(rx, ry, 0, 0);
            }

            if (hueGrid.ActualWidth > 14)
            {
                double hx = Math.Clamp((hue / 360.0) * (hueGrid.ActualWidth - 14), 0, hueGrid.ActualWidth - 14);
                hueThumb.Margin = new Thickness(hx, 0, 0, 0);
            }

            if (liveApply)
            {
                var s = SettingsService.Current;
                s.SolidColorHex = hex;
                bool nowIsLight = ThemeHelper.IsLightColor(picked);
                _shell.Background = ModalChromeBuilder.ResolveShellSurface(s, nowIsLight);
                if (nowIsLight != _renderedIsLight)
                {
                    UpdateBrushes(nowIsLight);
                    onContrastFlip(nowIsLight);
                }
            }
        }

        svGrid.Loaded += (_, _) => SyncVisuals(false);
        svGrid.SizeChanged += (_, _) => SyncVisuals(false);
        hueGrid.Loaded += (_, _) => SyncVisuals(false);
        hueGrid.SizeChanged += (_, _) => SyncVisuals(false);

        bool svDragging = false;
        void ApplySv(MouseEventArgs e)
        {
            if (svGrid.ActualWidth <= 1 || svGrid.ActualHeight <= 1) return;
            var p = e.GetPosition(svGrid);
            sat = Math.Clamp(p.X / svGrid.ActualWidth, 0, 1);
            val = Math.Clamp(1.0 - (p.Y / svGrid.ActualHeight), 0, 1);
            SyncVisuals(true);
        }
        svGrid.MouseLeftButtonDown += (_, e) => { svDragging = true; svGrid.CaptureMouse(); ApplySv(e); e.Handled = true; };
        svGrid.MouseMove += (_, e) => { if (svDragging) ApplySv(e); };
        svGrid.MouseLeftButtonUp += (_, e) =>
        {
            if (!svDragging) return;
            svDragging = false;
            svGrid.ReleaseMouseCapture();
            onCommitHex(ThemeHelper.ToHex(ThemeHelper.HsvToRgb(hue, sat, val)));
            e.Handled = true;
        };
        KeyboardNavHelper.AttachFocusRing(svClip, isLight, cornerRadius: 8, outset: 1.5, accessibleName: "Color saturation and brightness");
        svClip.KeyDown += (_, e) =>
        {
            if (e.Handled) return;
            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 0.02 : 0.05;
            bool changed = true;
            switch (e.Key)
            {
                case Key.Left: sat = Math.Clamp(sat - step, 0, 1); break;
                case Key.Right: sat = Math.Clamp(sat + step, 0, 1); break;
                case Key.Up: val = Math.Clamp(val + step, 0, 1); break;
                case Key.Down: val = Math.Clamp(val - step, 0, 1); break;
                default: changed = false; break;
            }
            if (!changed) return;
            e.Handled = true;
            SyncVisuals(true);
            SaveAndNotify();
        };

        bool hueDragging = false;
        void ApplyHue(MouseEventArgs e)
        {
            if (hueGrid.ActualWidth <= 14) return;
            double x = e.GetPosition(hueGrid).X - 7;
            hue = Math.Clamp(x / (hueGrid.ActualWidth - 14), 0, 1) * 360.0;
            SyncVisuals(true);
        }
        hueGrid.MouseLeftButtonDown += (_, e) => { hueDragging = true; hueGrid.CaptureMouse(); ApplyHue(e); e.Handled = true; };
        hueGrid.MouseMove += (_, e) => { if (hueDragging) ApplyHue(e); };
        hueGrid.MouseLeftButtonUp += (_, e) =>
        {
            if (!hueDragging) return;
            hueDragging = false;
            hueGrid.ReleaseMouseCapture();
            onCommitHex(ThemeHelper.ToHex(ThemeHelper.HsvToRgb(hue, sat, val)));
            e.Handled = true;
        };
        KeyboardNavHelper.AttachFocusRing(hueGrid, isLight, cornerRadius: 8, outset: 1.5, accessibleName: "Color hue");
        hueGrid.KeyDown += (_, e) =>
        {
            if (e.Handled) return;
            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 3.0 : 12.0;
            if (e.Key == Key.Left) hue = Math.Clamp(hue - step, 0, 360);
            else if (e.Key == Key.Right) hue = Math.Clamp(hue + step, 0, 360);
            else if (e.Key == Key.Home) hue = 0;
            else if (e.Key == Key.End) hue = 360;
            else return;

            e.Handled = true;
            SyncVisuals(true);
            SaveAndNotify();
        };

        hexBox.TextChanged += (_, _) =>
        {
            if (updatingHex) return;
            string raw = hexBox.Text.Trim();
            if (!raw.StartsWith('#')) raw = "#" + raw;
            if (raw.Length == 7)
            {
                try
                {
                    if (ColorConverter.ConvertFromString(raw) is Color parsed)
                    {
                        (hue, sat, val) = ThemeHelper.RgbToHsv(parsed);
                        SyncVisuals(liveApply: true, syncHexBox: false);
                    }
                }
                catch { }
            }
        };
        hexBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                string raw = hexBox.Text.Trim();
                if (!raw.StartsWith('#')) raw = "#" + raw;
                if (raw.Length == 7) onCommitHex(raw.ToUpperInvariant());
                e.Handled = true;
            }
        };
        hexBox.LostFocus += (_, _) =>
        {
            string raw = hexBox.Text.Trim();
            if (!raw.StartsWith('#')) raw = "#" + raw;
            if (raw.Length == 7 && !string.Equals(raw, currentHex, StringComparison.OrdinalIgnoreCase))
            {
                onCommitHex(raw.ToUpperInvariant());
            }
        };

        stack.Children.Add(svClip);
        stack.Children.Add(hueGrid);

        var swatchPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var hex in swatches)
        {
            bool isSel = string.Equals(hex, currentHex, StringComparison.OrdinalIgnoreCase);
            var col = ThemeHelper.ParseHexColor(hex);
            var swatch = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(col),
                BorderBrush = isSel ? ModalChromeBuilder.AccentFill(isLight) : ModalChromeBuilder.GlassCardRim(isLight),
                BorderThickness = new Thickness(isSel ? 2 : 1),
                Cursor = Cursors.Hand
            };
            string picked = hex;
            string swKey = $"SolidSwatch:{picked}";
            void PickSwatch()
            {
                if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = swKey;
                onCommitHex(picked);
            }
            swatch.MouseLeftButtonUp += (_, _) => PickSwatch();
            KeyboardNavHelper.MakeInteractive(swatch, PickSwatch, isLight, accessibleName: $"Color {picked}", cornerRadius: 10, outset: 1.5);
            _focusTargets[swKey] = swatch;
            swatchBorders.Add((swatch, hex));
            swatchPanel.Children.Add(swatch);
        }
        stack.Children.Add(swatchPanel);

        return stack;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static string? PickFolder(string initialDir)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = initialDir };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private async Task DownloadWhisperModelInSettingsAsync(string quality)
    {
        _whisperDownloading = true;
        _whisperProgressPct = 0;
        _whisperDownloadCts = new CancellationTokenSource();
        BuildSectionContent(IsLight);
        try
        {
            var progress = new Progress<double>(p =>
            {
                int pct = (int)Math.Round(p * 100);
                if (pct != _whisperProgressPct)
                {
                    _whisperProgressPct = pct;
                    if (_activeSection == "Voice")
                    {
                        if (_whisperDescTb is not null) _whisperDescTb.Text = $"Downloading… {pct}%";
                        if (_whisperBtnPctTb is not null) _whisperBtnPctTb.Text = $"{pct}%";
                    }
                }
            });
            await WhisperVoiceService.DownloadModelAsync(quality, progress, _whisperDownloadCts.Token);
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            _whisperDownloading = false;
            _whisperDownloadCts?.Dispose();
            _whisperDownloadCts = null;
            if (_activeSection == "Voice") BuildSectionContent(IsLight);
        }
    }

    private static void ApplyStartupRegistry(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            key.DeleteValue("Winch", throwOnMissingValue: false);
            if (enable)
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe)) key.SetValue("Orby", $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue("Orby", throwOnMissingValue: false);
            }
        }
        catch { }
    }

    private void NotifyLiveWithoutSave()
    {
        _suppressSelfRebuild = true;
        try
        {
            _onSettingsChanged();
        }
        finally
        {
            _suppressSelfRebuild = false;
        }
    }

    private void SaveAndNotify()
    {
        SettingsService.Save();
        NotifyLiveWithoutSave();
    }
}
