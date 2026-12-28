using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Winch.Core.Settings;
using Winch.Core.Win32;
using Winch.Features.Clipboard;
using Winch.Features.Dropper;
using Winch.UI.Theme;

namespace Winch.UI.Modals;

/// <summary>
/// Visual-first Clipboard Glass Pod (r = 24, top grabber, History / Emoji / Symbols, live Search, 3-dot contextual menu, Select Mode).
/// </summary>
public sealed class ClipboardModalWindow : GlassModalWindow
{
    private static readonly string[] Tabs = ["History", "Emoji", "Kaomoji", "Symbols"];

    private readonly ClipboardHistoryService _historyService;
    private readonly DropperService? _dropperService;
    private readonly Action<BitmapSource>? _onOpenPreview;

    private readonly Border _shell = new();
    private readonly Border _selectHeaderHost = new();
    private readonly ScrollViewer _scroll = new();
    private readonly StackPanel _scrollStack = new();
    private readonly Border _headerHost = new();
    private readonly Border _stickyPlaceholder = new();
    private readonly StackPanel _body = new();
    private readonly TranslateTransform _bodySlide = new();
    private readonly Border _stickyTabLayer = new();
    private readonly TranslateTransform _stickyTabTranslate = new();
    private Border? _stickyTabSeg;
    private bool _isTabSticky;

    private sealed class CachedGridTab
    {
        public required StackPanel Container { get; init; }
        public required List<List<(Border Cell, string Symbol)>> SymbolRows { get; init; }
        public required List<(FrameworkElement Header, Border PillBtn, TextBlock Label)> JumpBindings { get; init; }
        public Border? JumpPillVisual { get; set; }
        public StackPanel? JumpPanel { get; set; }
        public Border? JumpActivePill { get; set; }
        public TranslateTransform? JumpPillTranslate { get; set; }
        public int NextGroupIndex { get; set; }
        public bool IsComplete { get; set; }
    }

    private readonly Dictionary<(string Tab, bool IsLight, bool IsSolid), CachedGridTab> _gridTabCache = new();
    private int _gridBuildGeneration;
    private bool _lastThemeIsLight;
    private bool _lastThemeIsSolid;

    private readonly Border _floatingJumpHost = new();
    private readonly TranslateTransform _jumpHostTranslate = new(0, 8);
    private readonly DispatcherTimer _jumpHideTimer;
    private bool _jumpVisible;
    private bool _jumpHovering;
    private long _suppressJumpRevealUntil;
    private readonly Border _footerHost = new();
    private List<(FrameworkElement Header, Border PillBtn, TextBlock Label)> _jumpBindings = [];
    private StackPanel? _jumpPanel;
    private Border? _jumpActivePill;
    private TranslateTransform? _jumpPillTranslate;
    private int _activeJumpIdx = -1;
    private long _jumpClickGuardUntil;

    // Inline expanding header search controls
    private TextBlock? _headerTitleTb;
    private Border? _clearBtn;
    private Border? _searchPill;
    private TextBox? _searchBox;
    private TextBlock? _searchPlaceholder;
    private Border? _searchClearBtn;

    private string _activeTab = "History";
    private string? _pendingConfirmId;
    private string? _expandedMultiId;
    private string? _editingId;
    private bool _searchOpen;
    private string _searchQuery = string.Empty;
    private bool _suppressSearchRebuild;
    private bool _selectMode;
    private readonly HashSet<string> _selectedIds = [];
    private System.Windows.Controls.Primitives.Popup? _activeMenu;
    private IntPtr _previousExternalHwnd;

    // Keyboard navigation registries rebuilt with body content
    private readonly List<(Border Card, ClipboardEntry Entry, Border? MoreBtn)> _historyCards = [];
    private readonly List<List<(Border Cell, string Symbol)>> _symbolRows = [];
    private string? _pendingFocusEntryId;
    private bool _pendingFocusTabSeg;

    public ClipboardModalWindow(
        SettingsService settingsService,
        ClipboardHistoryService historyService,
        Action onBackToPopup,
        DropperService? dropperService = null,
        Action<BitmapSource>? onOpenPreview = null)
        : base(settingsService, onBackToPopup, noActivate: false, cornerRadius: 24)
    {
        _historyService = historyService;
        _dropperService = dropperService;
        _onOpenPreview = onOpenPreview;
        _historyService.HistoryChanged += () => Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible) RebuildBodyOnly();
        });

        Width = 360;
        Height = 376;
        SizeToContent = SizeToContent.Manual;

        _shell.CornerRadius = new CornerRadius(24);
        _shell.BorderThickness = new Thickness(1);
        _shell.ClipToBounds = true;

        _jumpHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _jumpHideTimer.Tick += (_, _) =>
        {
            _jumpHideTimer.Stop();
            if (!_jumpHovering) SetJumpOverlayVisible(false);
        };

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Select-mode pinned header
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Full-bleed scroll stage
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Select-mode footer

        layout.SizeChanged += (_, _) =>
        {
            if (layout.ActualWidth > 0 && layout.ActualHeight > 0)
            {
                layout.Clip = new RectangleGeometry(
                    new Rect(0, 0, layout.ActualWidth, layout.ActualHeight), 23, 23);
            }
        };

        _selectHeaderHost.Padding = new Thickness(14, 9, 14, 0);
        _selectHeaderHost.Visibility = Visibility.Collapsed;
        Grid.SetRow(_selectHeaderHost, 0);
        layout.Children.Add(_selectHeaderHost);

        // Full-bleed scroll stage: Header + Placeholder + Body scroll together cleanly edge-to-edge
        var stage = new Grid();

        _headerHost.Margin = new Thickness(14, 9, 14, 0);
        _stickyPlaceholder.Height = 34;
        _stickyPlaceholder.Margin = new Thickness(14, 0, 14, 10);
        _stickyPlaceholder.IsHitTestVisible = false;
        _body.Margin = new Thickness(14, 0, 14, 14);
        _body.RenderTransform = _bodySlide;

        _scrollStack.Children.Add(_headerHost);
        _scrollStack.Children.Add(_stickyPlaceholder);
        _scrollStack.Children.Add(_body);

        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.Focusable = false;
        _scroll.FocusVisualStyle = null;
        _scroll.Content = _scrollStack;
        _scroll.ScrollChanged += OnScrollChanged;
        _stickyPlaceholder.SizeChanged += (_, _) => UpdateStickyTabPosition();
        stage.Children.Add(_scroll);

        // Top 10px drag handle strip so the modal remains draggable even after the header scrolls away
        var topDragStrip = new Border
        {
            Height = 10,
            VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll
        };
        topDragStrip.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);
        stage.Children.Add(topDragStrip);

        // Floating sticky tab pill (no opaque outer box/margin; only the pill itself floats cleanly over items)
        _stickyTabLayer.VerticalAlignment = VerticalAlignment.Top;
        _stickyTabLayer.HorizontalAlignment = HorizontalAlignment.Stretch;
        _stickyTabLayer.Margin = new Thickness(14, 0, 14, 0);
        _stickyTabLayer.RenderTransform = _stickyTabTranslate;
        _stickyTabLayer.PreviewMouseWheel += (_, e) =>
        {
            if (SmoothScrollHelper.WheelScroll(_scroll, e.Delta)) e.Handled = true;
        };
        stage.Children.Add(_stickyTabLayer);

        // Scroll-only category indicator pill for Emoji / Kaomoji / Symbols (hidden at rest, appears on scroll)
        _floatingJumpHost.HorizontalAlignment = HorizontalAlignment.Center;
        _floatingJumpHost.VerticalAlignment = VerticalAlignment.Bottom;
        _floatingJumpHost.Margin = new Thickness(14, 0, 14, 12);
        _floatingJumpHost.Opacity = 0;
        _floatingJumpHost.IsHitTestVisible = false;
        _floatingJumpHost.RenderTransform = _jumpHostTranslate;
        _floatingJumpHost.Visibility = Visibility.Collapsed;
        _floatingJumpHost.MouseEnter += (_, _) =>
        {
            _jumpHovering = true;
            _jumpHideTimer.Stop();
        };
        _floatingJumpHost.MouseLeave += (_, _) =>
        {
            _jumpHovering = false;
            if (_jumpVisible)
            {
                _jumpHideTimer.Interval = TimeSpan.FromMilliseconds(850);
                _jumpHideTimer.Start();
            }
        };
        _floatingJumpHost.PreviewMouseWheel += (_, e) =>
        {
            if (SmoothScrollHelper.WheelScroll(_scroll, e.Delta)) e.Handled = true;
        };
        stage.Children.Add(_floatingJumpHost);

        Grid.SetRow(stage, 1);
        layout.Children.Add(stage);

        _footerHost.Padding = new Thickness(14, 4, 14, 12);
        _footerHost.Visibility = Visibility.Collapsed;
        Grid.SetRow(_footerHost, 2);
        layout.Children.Add(_footerHost);

        _shell.Child = layout;
        Content = WrapWithGlassBackdrop(_shell);
        EnableUserResize(ModalResizeAxes.Both, minWidth: 300, minHeight: 280);

        _shell.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_searchOpen && _searchPill is not null && e.OriginalSource is DependencyObject src && !IsDescendantOf(src, _searchPill))
            {
                if (string.IsNullOrWhiteSpace(_searchQuery))
                {
                    CollapseHeaderSearch(clearQuery: false);
                }
            }
        };
        Deactivated += (_, _) =>
        {
            RememberExternalWindow(NativeMethods.GetForegroundWindow());
            if (_searchOpen && string.IsNullOrWhiteSpace(_searchQuery))
            {
                CollapseHeaderSearch(clearQuery: false);
            }
        };

        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource src)
            {
                src.AddHook(WndProcHook);
            }
        };

        PreviewKeyDown += OnPreviewKeyDown;
        Rebuild();
    }

    private const int WM_ACTIVATE = 0x0006;

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_ACTIVATE && (wParam.ToInt64() & 0xFFFF) != 0 && lParam != IntPtr.Zero)
        {
            // lParam is the exact external window that just lost focus when user clicked Clipboard
            RememberExternalWindow(lParam);
        }
        return IntPtr.Zero;
    }

    private void RememberExternalWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid != 0 && pid != (uint)Environment.ProcessId)
        {
            _previousExternalHwnd = hwnd;
        }
    }

    public void CaptureTargetWindow(IntPtr hwnd) => RememberExternalWindow(hwnd);

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        bool isLight = EffectiveIsLight;
        bool isSolid = string.Equals(SettingsService.Current.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);
        if (isLight != _lastThemeIsLight || isSolid != _lastThemeIsSolid)
        {
            _gridBuildGeneration++;
            _gridTabCache.Clear();
            _lastThemeIsLight = isLight;
            _lastThemeIsSolid = isSolid;
        }
        Rebuild();
    }

    protected override bool HandleEscapeKey()
    {
        if (_activeMenu is { IsOpen: true })
        {
            _activeMenu.IsOpen = false;
            return true;
        }
        if (_editingId is not null)
        {
            _pendingFocusEntryId = _editingId;
            _editingId = null;
            RebuildBodyOnly();
            return true;
        }
        if (_expandedMultiId is not null)
        {
            _pendingFocusEntryId = _expandedMultiId;
            _expandedMultiId = null;
            RebuildBodyOnly();
            return true;
        }
        if (_pendingConfirmId is not null)
        {
            _pendingFocusEntryId = _pendingConfirmId;
            _pendingConfirmId = null;
            RebuildBodyOnly();
            return true;
        }
        if (_selectMode)
        {
            ExitSelectMode();
            return true;
        }
        if (_searchOpen)
        {
            CollapseHeaderSearch(clearQuery: true);
            return true;
        }
        return false;
    }

    private void SwitchTab(string picked, bool syncPill = true)
    {
        if (_activeTab == picked) return;

        int oldIdx = Math.Max(0, Array.IndexOf(Tabs, _activeTab));
        int newIdx = Math.Max(0, Array.IndexOf(Tabs, picked));
        int slideDir = newIdx >= oldIdx ? 1 : -1;

        _activeTab = picked;
        _pendingConfirmId = null;
        _expandedMultiId = null;
        _editingId = null;

        if (_searchOpen || !string.IsNullOrEmpty(_searchQuery))
        {
            _suppressSearchRebuild = true;
            try
            {
                _searchQuery = string.Empty;
                if (_searchBox is not null) _searchBox.Text = string.Empty;
                if (_searchOpen) CollapseHeaderSearch(clearQuery: false);
            }
            finally
            {
                _suppressSearchRebuild = false;
            }
        }

        if (syncPill)
        {
            ModalChromeBuilder.SyncSegmentedSelection(_stickyTabSeg, picked, invokeCallback: false);
        }

        _suppressJumpRevealUntil = Environment.TickCount64 + 220;
        SmoothScrollHelper.SnapTo(_scroll, 0);
        UpdateHeaderForActiveTab(animate: true);
        RebuildBodyOnly(slideDirection: slideDir);
        UpdateStickyTabPosition();
    }

    private void UpdateHeaderForActiveTab(bool animate)
    {
        if (_searchPlaceholder is not null)
        {
            _searchPlaceholder.Text = _activeTab switch
            {
                "Emoji" => "Search emoji",
                "Kaomoji" => "Search kaomoji",
                "Symbols" => "Search symbols",
                _ => "Search"
            };
        }

        if (_clearBtn is not null)
        {
            bool showClear = _activeTab == "History" && !_searchOpen;
            _clearBtn.IsHitTestVisible = showClear;
            KeyboardNavigation.SetIsTabStop(_clearBtn, showClear);
            double targetOpacity = showClear ? 1.0 : 0.0;
            if (animate)
            {
                _clearBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(135))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
            else
            {
                _clearBtn.BeginAnimation(OpacityProperty, null);
                _clearBtn.Opacity = targetOpacity;
            }
        }
    }

    private void PlayTabBodyTransition(int slideDirection)
    {
        if (slideDirection == 0)
        {
            _bodySlide.BeginAnimation(TranslateTransform.XProperty, null);
            _body.BeginAnimation(OpacityProperty, null);
            _bodySlide.X = 0;
            _body.Opacity = 1.0;
            return;
        }

        double startX = slideDirection * 24.0;
        var slideEase = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };

        _bodySlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startX, 0.0, TimeSpan.FromMilliseconds(195))
        {
            EasingFunction = slideEase
        });
        _body.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(165))
        {
            EasingFunction = fadeEase
        });
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        bool inTextBox = KeyboardNavHelper.IsTextInputFocused();

        if (ctrl && e.Key == Key.F && !_selectMode)
        {
            ExpandHeaderSearch();
            e.Handled = true;
            return;
        }

        // Ctrl+Tab / Ctrl+Shift+Tab or Ctrl+1..4 switches Clipboard tabs from anywhere
        if (ctrl && !_selectMode && _editingId is null)
        {
            if (e.Key == Key.Tab)
            {
                int curIdx = Math.Max(0, Array.IndexOf(Tabs, _activeTab));
                int nextIdx = (curIdx + (shift ? -1 : 1) + Tabs.Length) % Tabs.Length;
                SwitchTab(Tabs[nextIdx], syncPill: true);
                e.Handled = true;
                return;
            }
            if (!shift && !alt && e.Key is >= Key.D1 and <= Key.D4)
            {
                SwitchTab(Tabs[e.Key - Key.D1], syncPill: true);
                e.Handled = true;
                return;
            }
        }

        if (inTextBox || _editingId is not null) return;

        // Select mode shortcuts
        if (_selectMode)
        {
            if (ctrl && e.Key == Key.A)
            {
                if (_selectedIds.Count >= _historyCards.Count && _historyCards.Count > 0)
                {
                    _selectedIds.Clear();
                }
                else
                {
                    foreach (var item in _historyCards) _selectedIds.Add(item.Entry.Id);
                }
                int focusedIdx = _historyCards.FindIndex(c => c.Card.IsKeyboardFocusWithin);
                if (focusedIdx >= 0) _pendingFocusEntryId = _historyCards[focusedIdx].Entry.Id;
                Rebuild();
                e.Handled = true;
                return;
            }
            if (ctrl && e.Key == Key.C && _selectedIds.Count > 0)
            {
                var picked = _historyService.Entries.Where(en => _selectedIds.Contains(en.Id)).ToList();
                if (_historyService.CopyMultipleEntries(picked))
                {
                    ShowToast("Copied", picked.Count == 1 ? picked[0].Preview : $"{picked.Count} items");
                    ExitSelectMode();
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Delete && _selectedIds.Count > 0)
            {
                _historyService.RemoveMany(_selectedIds.ToList());
                ExitSelectMode();
                e.Handled = true;
                return;
            }
        }

        bool onTabSeg = _stickyTabSeg is not null && _stickyTabSeg.IsKeyboardFocusWithin;

        if (_selectMode || _activeTab == "History")
        {
            HandleHistoryNavigationKey(e, ctrl, shift, alt, onTabSeg);
        }
        else
        {
            HandleSymbolGridNavigationKey(e, onTabSeg);
        }
    }

    private void HandleHistoryNavigationKey(KeyEventArgs e, bool ctrl, bool shift, bool alt, bool onTabSeg)
    {
        if (_historyCards.Count == 0) return;

        int cur = _historyCards.FindIndex(c => c.Card.IsKeyboardFocusWithin);
        bool onCardDirectly = cur >= 0 && ReferenceEquals(Keyboard.FocusedElement, _historyCards[cur].Card);

        if (e.Key == Key.Down)
        {
            int next = cur < 0 ? 0 : Math.Min(_historyCards.Count - 1, cur + 1);
            KeyboardNavHelper.FocusByKeyboard(_historyCards[next].Card);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Up && cur >= 0)
        {
            if (cur == 0 && !_selectMode && _stickyTabSeg is not null)
            {
                KeyboardNavHelper.FocusByKeyboard(_stickyTabSeg);
            }
            else
            {
                KeyboardNavHelper.FocusByKeyboard(_historyCards[Math.Max(0, cur - 1)].Card);
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Home && !onTabSeg)
        {
            KeyboardNavHelper.FocusByKeyboard(_historyCards[0].Card);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.End && !onTabSeg)
        {
            KeyboardNavHelper.FocusByKeyboard(_historyCards[^1].Card);
            e.Handled = true;
            return;
        }

        if (cur < 0 || !onCardDirectly) return;
        var (_, entry, moreBtn) = _historyCards[cur];

        if (e.Key is Key.Enter or Key.Space)
        {
            ActivateHistoryCard(entry, SettingsService.Current.Clipboard.SafePasteConfirmation, fromKeyboard: true);
            e.Handled = true;
            return;
        }

        if (_selectMode) return;

        if (ctrl && !shift && !alt && e.Key == Key.C)
        {
            if (_historyService.CopyEntryOnly(entry)) ShowToast("Copied", entry.Preview);
            else ShowToast("Item unavailable", entry.Preview);
            e.Handled = true;
        }
        else if (!ctrl && !shift && !alt && e.Key == Key.Delete)
        {
            _pendingFocusEntryId = cur + 1 < _historyCards.Count
                ? _historyCards[cur + 1].Entry.Id
                : (cur > 0 ? _historyCards[cur - 1].Entry.Id : null);
            _historyService.Remove(entry.Id);
            e.Handled = true;
        }
        else if (!ctrl && !shift && !alt && e.Key == Key.F2 &&
                 entry.Kind == ClipboardEntryKind.Text && !entry.IsLink && !entry.TryParseColor(out _))
        {
            _editingId = entry.Id;
            RebuildBodyOnly();
            e.Handled = true;
        }
        else if (!ctrl && !shift && !alt && e.Key == Key.P)
        {
            _pendingFocusEntryId = entry.Id;
            _historyService.TogglePin(entry.Id);
            e.Handled = true;
        }
        else if ((e.Key == Key.Apps || (shift && e.Key == Key.F10)) && moreBtn is not null)
        {
            OpenEntryMenu(moreBtn, entry, EffectiveIsLight);
            e.Handled = true;
        }
    }

    private void HandleSymbolGridNavigationKey(KeyEventArgs e, bool onTabSeg)
    {
        if (_symbolRows.Count == 0) return;

        int curRow = -1, curCol = -1;
        for (int r = 0; r < _symbolRows.Count; r++)
        {
            for (int c = 0; c < _symbolRows[r].Count; c++)
            {
                if (_symbolRows[r][c].Cell.IsKeyboardFocused)
                {
                    curRow = r;
                    curCol = c;
                    break;
                }
            }
            if (curRow >= 0) break;
        }

        if (onTabSeg && e.Key == Key.Down)
        {
            KeyboardNavHelper.FocusByKeyboard(_symbolRows[0][0].Cell);
            e.Handled = true;
            return;
        }
        if (onTabSeg) return;

        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)) return;

        if (curRow < 0)
        {
            if (e.Key is Key.Down or Key.Right or Key.Home)
            {
                KeyboardNavHelper.FocusByKeyboard(_symbolRows[0][0].Cell);
                e.Handled = true;
            }
            return;
        }

        int nextRow = curRow, nextCol = curCol;
        switch (e.Key)
        {
            case Key.Left:
                if (curCol > 0) nextCol = curCol - 1;
                else if (curRow > 0) { nextRow = curRow - 1; nextCol = _symbolRows[nextRow].Count - 1; }
                break;

            case Key.Right:
                if (curCol + 1 < _symbolRows[curRow].Count) nextCol = curCol + 1;
                else if (curRow + 1 < _symbolRows.Count) { nextRow = curRow + 1; nextCol = 0; }
                break;

            case Key.Down:
                if (curRow + 1 < _symbolRows.Count)
                {
                    nextRow = curRow + 1;
                    nextCol = Math.Min(curCol, _symbolRows[nextRow].Count - 1);
                }
                break;

            case Key.Up:
                if (curRow > 0)
                {
                    nextRow = curRow - 1;
                    nextCol = Math.Min(curCol, _symbolRows[nextRow].Count - 1);
                }
                else if (_stickyTabSeg is not null)
                {
                    KeyboardNavHelper.FocusByKeyboard(_stickyTabSeg);
                    e.Handled = true;
                    return;
                }
                break;

            case Key.Home:
                nextRow = 0;
                nextCol = 0;
                break;

            case Key.End:
                nextRow = _symbolRows.Count - 1;
                nextCol = _symbolRows[nextRow].Count - 1;
                break;
        }

        KeyboardNavHelper.FocusByKeyboard(_symbolRows[nextRow][nextCol].Cell);
        e.Handled = true;
    }

    private void ActivateHistoryCard(ClipboardEntry captured, bool safePaste, bool fromKeyboard)
    {
        if (_selectMode)
        {
            if (!_selectedIds.Add(captured.Id)) _selectedIds.Remove(captured.Id);
            if (fromKeyboard) _pendingFocusEntryId = captured.Id;
            Rebuild();
            return;
        }

        if (captured.IsMultiFile)
        {
            _pendingConfirmId = null;
            _expandedMultiId = _expandedMultiId == captured.Id ? null : captured.Id;
            if (fromKeyboard) _pendingFocusEntryId = captured.Id;
            RebuildBodyOnly();
            return;
        }

        if (safePaste)
        {
            if (fromKeyboard && _pendingConfirmId == captured.Id)
            {
                _pendingConfirmId = null;
                ExecutePasteEntry(captured);
                return;
            }
            _expandedMultiId = null;
            _pendingConfirmId = _pendingConfirmId == captured.Id ? null : captured.Id;
            if (fromKeyboard) _pendingFocusEntryId = captured.Id;
            RebuildBodyOnly();
        }
        else
        {
            ExecutePasteEntry(captured);
        }
    }

    private void ExitSelectMode()
    {
        _selectMode = false;
        _selectedIds.Clear();
        Rebuild();
    }

    private void Rebuild()
    {
        bool isLight = EffectiveIsLight;
        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);

        _selectedIds.RemoveWhere(id => _historyService.Entries.All(e => e.Id != id));

        if (_selectMode)
        {
            _headerTitleTb = null;
            _clearBtn = null;
            _searchPill = null;
            _searchBox = null;
            _searchPlaceholder = null;
            _searchClearBtn = null;

            var doneBtn = ModalChromeBuilder.CreatePillButton("Done", isPrimary: true, ExitSelectMode, isLight, height: 26);
            doneBtn.Padding = new Thickness(12, 0, 12, 0);
            doneBtn.Margin = new Thickness(0, 0, 6, 0);

            _selectHeaderHost.Child = ModalChromeBuilder.BuildHeader(
                $"{_selectedIds.Count} selected",
                onBack: ExitSelectMode,
                onClose: HandleCloseClick,
                onDrag: BeginWindowDrag,
                isLight: isLight,
                showGrabber: true,
                rightExtras: doneBtn,
                showBack: false,
                titleFontSize: 13.5);
            _selectHeaderHost.Visibility = Visibility.Visible;

            _headerHost.Child = null;
            _headerHost.Visibility = Visibility.Collapsed;
            _stickyPlaceholder.Visibility = Visibility.Collapsed;
            _stickyTabLayer.Child = null;
            _stickyTabLayer.Visibility = Visibility.Collapsed;
            _stickyTabSeg = null;
            _isTabSticky = false;
            _body.Margin = new Thickness(14, 2, 14, 14);

            BuildSelectFooter(isLight);
        }
        else
        {
            _selectHeaderHost.Child = null;
            _selectHeaderHost.Visibility = Visibility.Collapsed;
            _headerHost.Visibility = Visibility.Visible;
            _stickyPlaceholder.Visibility = Visibility.Visible;
            _body.Margin = new Thickness(14, 0, 14, 14);

            BuildClipboardHeader(isLight);
            BuildSubBar(isLight);

            _footerHost.Child = null;
            _footerHost.Visibility = Visibility.Collapsed;
        }

        RebuildBodyOnly();
        UpdateStickyTabPosition();
        _ = Dispatcher.BeginInvoke(UpdateStickyTabPosition, DispatcherPriority.Loaded);
    }

    private void BuildClipboardHeader(bool isLight)
    {
        var outer = new Grid
        {
            Margin = new Thickness(0, 0, 0, 10),
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll
        };
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);

        var grabber = ModalChromeBuilder.CreateTopGrabber(isLight);
        Grid.SetRow(grabber, 0);
        outer.Children.Add(grabber);

        var row = new Grid { Height = 26 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var backBtn = ModalChromeBuilder.CreateCircleIconButton(LucideIcons.ChevronLeft, 13, 13, HandleBackClick, isLight, tooltip: "Back");
        backBtn.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(backBtn, 0);
        row.Children.Add(backBtn);

        // Center slot holds both the "Clipboard" title (fades out) and the right-anchored expanding search pill!
        var centerSlot = new Grid { ClipToBounds = true };
        centerSlot.SizeChanged += (_, _) =>
        {
            if (_searchOpen && _searchPill is not null && centerSlot.ActualWidth > 40)
            {
                _searchPill.BeginAnimation(WidthProperty, null);
                _searchPill.Width = Math.Max(140, centerSlot.ActualWidth - 6);
            }
        };

        _headerTitleTb = new TextBlock
        {
            Text = "Clipboard",
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Opacity = _searchOpen ? 0.0 : 1.0,
            IsHitTestVisible = false
        };
        centerSlot.Children.Add(_headerTitleTb);

        // Clear pill sits to the left of Search on the History tab and smoothly fades in/out on tab or search changes
        _clearBtn = ModalChromeBuilder.CreatePillButton("Clear", false, () => _historyService.Clear(), isLight, height: 26);
        _clearBtn.Padding = new Thickness(10, 0, 10, 0);
        _clearBtn.HorizontalAlignment = HorizontalAlignment.Right;
        _clearBtn.VerticalAlignment = VerticalAlignment.Center;
        _clearBtn.Margin = new Thickness(0, 0, 38, 0);
        bool showClearNow = _activeTab == "History" && !_searchOpen;
        _clearBtn.Opacity = showClearNow ? 1.0 : 0.0;
        _clearBtn.IsHitTestVisible = showClearNow;
        KeyboardNavigation.SetIsTabStop(_clearBtn, showClearNow);
        centerSlot.Children.Add(_clearBtn);

        // Inline expanding Search pill anchored right next to Close (X) across ALL tabs
        var idleBg = ModalChromeBuilder.SurfaceRow(isLight);
        var hoverBg = ModalChromeBuilder.SurfaceHover(isLight);

        var pillGrid = new Grid();
        pillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        pillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var ico = LucideIcons.Create(LucideIcons.Search, 12, ModalChromeBuilder.TextPrimary(isLight), 2.0);
        ico.HorizontalAlignment = HorizontalAlignment.Center;
        ico.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(ico, 0);
        pillGrid.Children.Add(ico);

        var inputHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
        string placeholderText = _activeTab switch
        {
            "Emoji" => "Search emoji",
            "Kaomoji" => "Search kaomoji",
            "Symbols" => "Search symbols",
            _ => "Search"
        };
        _searchPlaceholder = new TextBlock
        {
            Text = placeholderText,
            Foreground = ModalChromeBuilder.TextMuted(isLight),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Visible : Visibility.Collapsed
        };
        _searchBox = new TextBox
        {
            Text = _searchQuery,
            FontSize = 11,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            CaretBrush = ModalChromeBuilder.TextPrimary(isLight),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            Visibility = _searchOpen ? Visibility.Visible : Visibility.Collapsed
        };
        _searchBox.TextChanged += (_, _) =>
        {
            _searchQuery = _searchBox.Text;
            if (_searchPlaceholder is not null)
                _searchPlaceholder.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Visible : Visibility.Collapsed;
            if (_searchClearBtn is not null)
                _searchClearBtn.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Collapsed : Visibility.Visible;
            if (!_suppressSearchRebuild) RebuildBodyOnly();
        };
        _searchBox.LostFocus += (_, _) =>
        {
            if (_searchOpen && string.IsNullOrWhiteSpace(_searchQuery))
            {
                CollapseHeaderSearch(clearQuery: false);
            }
        };
        _searchBox.PreviewKeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Down)
            {
                if (_activeTab == "History" && _historyCards.Count > 0)
                {
                    KeyboardNavHelper.FocusByKeyboard(_historyCards[0].Card);
                    ke.Handled = true;
                }
                else if (_symbolRows.Count > 0 && _symbolRows[0].Count > 0)
                {
                    KeyboardNavHelper.FocusByKeyboard(_symbolRows[0][0].Cell);
                    ke.Handled = true;
                }
            }
            else if (ke.Key == Key.Enter)
            {
                if (_activeTab == "History" && _historyCards.Count > 0)
                {
                    ActivateHistoryCard(_historyCards[0].Entry, SettingsService.Current.Clipboard.SafePasteConfirmation, fromKeyboard: true);
                    ke.Handled = true;
                }
                else if (_symbolRows.Count > 0 && _symbolRows[0].Count > 0)
                {
                    ExecutePasteSymbol(_symbolRows[0][0].Symbol);
                    ke.Handled = true;
                }
            }
        };
        _searchBox.MouseLeftButtonDown += (_, e) => e.Handled = true;
        inputHost.Children.Add(_searchPlaceholder);
        inputHost.Children.Add(_searchBox);
        Grid.SetColumn(inputHost, 1);
        pillGrid.Children.Add(inputHost);

        _searchClearBtn = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(2, 0, 4, 0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = "Clear search",
            Visibility = (_searchOpen && !string.IsNullOrEmpty(_searchQuery)) ? Visibility.Visible : Visibility.Collapsed,
            Child = LucideIcons.Create(LucideIcons.CloseX, 10, ModalChromeBuilder.TextMuted(isLight), 2.1)
        };
        _searchClearBtn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        _searchClearBtn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            CollapseHeaderSearch(clearQuery: true);
        };
        Grid.SetColumn(_searchClearBtn, 2);
        pillGrid.Children.Add(_searchClearBtn);

        _searchPill = new Border
        {
            Width = _searchOpen ? 248 : 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Background = _searchOpen ? hoverBg : idleBg,
            BorderBrush = _searchOpen ? ModalChromeBuilder.GlassRimBrush(isLight) : ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Cursor = _searchOpen ? Cursors.IBeam : Cursors.Hand,
            ToolTip = _searchOpen ? null : "Search (Ctrl+F)",
            Child = pillGrid
        };
        _searchPill.MouseEnter += (_, _) =>
        {
            if (!_searchOpen) _searchPill.Background = hoverBg;
        };
        _searchPill.MouseLeave += (_, _) =>
        {
            if (!_searchOpen) _searchPill.Background = idleBg;
        };
        _searchPill.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (!_searchOpen) ExpandHeaderSearch();
            else _searchBox?.Focus();
        };
        KeyboardNavHelper.MakeInteractive(
            _searchPill,
            ExpandHeaderSearch,
            isLight,
            accessibleName: "Search",
            cornerRadius: 13,
            canActivate: () => !_searchOpen);
        KeyboardNavigation.SetIsTabStop(_searchPill, !_searchOpen);

        centerSlot.Children.Add(_searchPill);

        Grid.SetColumn(centerSlot, 1);
        row.Children.Add(centerSlot);

        var closeBtn = ModalChromeBuilder.CreateCircleIconButton(LucideIcons.CloseX, 12, 12, HandleCloseClick, isLight, tooltip: "Close");
        Grid.SetColumn(closeBtn, 2);
        row.Children.Add(closeBtn);

        Grid.SetRow(row, 1);
        outer.Children.Add(row);
        _headerHost.Child = outer;
    }

    private void ExpandHeaderSearch()
    {
        if (_searchPill is null || _searchBox is null || _searchOpen) return;
        SmoothScrollHelper.ScrollToSmooth(_scroll, 0);
        _searchOpen = true;
        bool isLight = EffectiveIsLight;

        _searchPill.Background = ModalChromeBuilder.SurfaceHover(isLight);
        _searchPill.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);
        _searchPill.Cursor = Cursors.IBeam;
        _searchPill.ToolTip = null;
        KeyboardNavigation.SetIsTabStop(_searchPill, false);
        _searchBox.Visibility = Visibility.Visible;
        if (_searchPlaceholder is not null)
            _searchPlaceholder.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Visible : Visibility.Collapsed;
        if (_searchClearBtn is not null)
            _searchClearBtn.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Collapsed : Visibility.Visible;

        double targetW = 248;
        if (_searchPill.Parent is FrameworkElement parent && parent.ActualWidth > 40)
        {
            targetW = Math.Max(140, parent.ActualWidth - 6);
        }

        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        _searchPill.BeginAnimation(WidthProperty, new DoubleAnimation(26, targetW, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        _headerTitleTb?.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
        if (_clearBtn is not null)
        {
            _clearBtn.IsHitTestVisible = false;
            KeyboardNavigation.SetIsTabStop(_clearBtn, false);
            _clearBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(110)) { EasingFunction = ease });
        }

        _ = Dispatcher.BeginInvoke(() =>
        {
            _searchBox?.Focus();
            if (_searchBox is not null) _searchBox.CaretIndex = _searchBox.Text.Length;
        });
    }

    private void CollapseHeaderSearch(bool clearQuery)
    {
        if (!_searchOpen) return;
        _searchOpen = false;
        bool isLight = EffectiveIsLight;

        if (clearQuery && !string.IsNullOrEmpty(_searchQuery))
        {
            _searchQuery = string.Empty;
            if (_searchBox is not null) _searchBox.Text = string.Empty;
            RebuildBodyOnly();
        }

        if (_searchPill is not null)
        {
            _searchPill.Background = ModalChromeBuilder.SurfaceRow(isLight);
            _searchPill.BorderBrush = ModalChromeBuilder.GlassCardRim(isLight);
            _searchPill.Cursor = Cursors.Hand;
            _searchPill.ToolTip = "Search (Ctrl+F)";
            KeyboardNavigation.SetIsTabStop(_searchPill, true);
            if (_searchClearBtn is not null) _searchClearBtn.Visibility = Visibility.Collapsed;
            if (_searchPlaceholder is not null) _searchPlaceholder.Visibility = Visibility.Collapsed;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var collapseAnim = new DoubleAnimation(26, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease };
            collapseAnim.Completed += (_, _) =>
            {
                if (!_searchOpen && _searchBox is not null)
                    _searchBox.Visibility = Visibility.Collapsed;
            };
            _searchPill.BeginAnimation(WidthProperty, collapseAnim);
            _headerTitleTb?.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            if (_clearBtn is not null && _activeTab == "History")
            {
                _clearBtn.IsHitTestVisible = true;
                KeyboardNavigation.SetIsTabStop(_clearBtn, true);
                _clearBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            }
        }

        Keyboard.ClearFocus();
    }

    private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
    {
        DependencyObject? cur = node;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, ancestor)) return true;
            cur = cur is Visual ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void BuildSubBar(bool isLight)
    {
        var seg = ModalChromeBuilder.CreateSegmentedControl(Tabs, _activeTab, picked =>
        {
            SwitchTab(picked, syncPill: false);
        }, isLight, stretchEqual: true, fireImmediately: true);
        seg.HorizontalAlignment = HorizontalAlignment.Stretch;
        seg.SizeChanged += (_, _) =>
        {
            if (seg.ActualHeight > 0 && Math.Abs(_stickyPlaceholder.Height - seg.ActualHeight) > 0.5)
            {
                _stickyPlaceholder.Height = seg.ActualHeight;
                UpdateStickyTabPosition();
            }
        };

        _stickyTabSeg = seg;
        _isTabSticky = false;
        _stickyTabLayer.Child = seg;
        _stickyTabLayer.Visibility = Visibility.Visible;
        ApplyStickyTabVisual(isStuck: false, isLight);

        if (_pendingFocusTabSeg)
        {
            _pendingFocusTabSeg = false;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () => KeyboardNavHelper.FocusByKeyboard(_stickyTabSeg));
        }
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        UpdateStickyTabPosition();
        SyncActiveJumpOnScroll();

        if (Environment.TickCount64 >= _suppressJumpRevealUntil &&
            Math.Abs(e.VerticalChange) > 0.5 &&
            _jumpBindings.Count > 0 &&
            _floatingJumpHost.Visibility == Visibility.Visible)
        {
            SetJumpOverlayVisible(true);
            if (!_jumpHovering)
            {
                _jumpHideTimer.Stop();
                _jumpHideTimer.Interval = TimeSpan.FromMilliseconds(1100);
                _jumpHideTimer.Start();
            }
        }
    }

    private void UpdateStickyTabPosition()
    {
        if (_selectMode || _stickyTabLayer.Visibility != Visibility.Visible || !_stickyPlaceholder.IsLoaded || !_scrollStack.IsLoaded)
            return;

        double placeholderY = _stickyPlaceholder.TranslatePoint(new Point(0, 0), _scrollStack).Y;
        const double stickyTop = 10.0;
        double desiredY = placeholderY - _scroll.VerticalOffset;
        bool stuck = desiredY <= stickyTop;
        _stickyTabTranslate.Y = Math.Max(stickyTop, desiredY);

        if (stuck != _isTabSticky)
        {
            _isTabSticky = stuck;
            ApplyStickyTabVisual(stuck, EffectiveIsLight);
        }
    }

    private static Brush CreateTranslucentPillSurface(bool isLight) =>
        new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops = isLight
                ?
                [
                    new GradientStop(Color.FromArgb(0xDC, 0xF7, 0xF9, 0xFD), 0.0),
                    new GradientStop(Color.FromArgb(0xD0, 0xEC, 0xF0, 0xF8), 1.0)
                ]
                :
                [
                    new GradientStop(Color.FromArgb(0xD8, 0x1E, 0x1E, 0x28), 0.0),
                    new GradientStop(Color.FromArgb(0xCC, 0x14, 0x14, 0x1D), 1.0)
                ]
        };

    private void ApplyStickyTabVisual(bool isStuck, bool isLight)
    {
        if (_stickyTabSeg is null) return;
        bool isSolid = string.Equals(SettingsService.Current.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);

        if (isStuck)
        {
            _stickyTabSeg.Background = isSolid
                ? ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight)
                : CreateTranslucentPillSurface(isLight);
            _stickyTabSeg.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);
        }
        else
        {
            _stickyTabSeg.Background = new SolidColorBrush(isLight
                ? Color.FromArgb(0x18, 0x11, 0x11, 0x16)
                : Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            _stickyTabSeg.BorderBrush = ModalChromeBuilder.GlassCardRim(isLight);
        }
    }

    private void SetJumpOverlayVisible(bool show)
    {
        if (_jumpVisible == show) return;
        _jumpVisible = show;
        _floatingJumpHost.IsHitTestVisible = show;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(show ? 150 : 220);
        _floatingJumpHost.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1.0 : 0.0, dur) { EasingFunction = ease });
        _jumpHostTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(show ? 0.0 : 8.0, dur) { EasingFunction = ease });
    }

    private void BuildSelectFooter(bool isLight)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        bool hasSelection = _selectedIds.Count > 0;

        var copyPill = ModalChromeBuilder.CreatePillButton("Copy", false, () =>
        {
            if (!hasSelection) return;
            var picked = _historyService.Entries.Where(e => _selectedIds.Contains(e.Id)).ToList();
            if (_historyService.CopyMultipleEntries(picked))
            {
                ShowToast("Copied", picked.Count == 1 ? picked[0].Preview : $"{picked.Count} items");
                ExitSelectMode();
            }
        }, isLight, height: 28);
        copyPill.Opacity = hasSelection ? 1.0 : 0.45;
        Grid.SetColumn(copyPill, 0);
        grid.Children.Add(copyPill);

        var pinPill = ModalChromeBuilder.CreatePillButton("Pin", false, () =>
        {
            if (!hasSelection) return;
            _historyService.PinMany(_selectedIds.ToList());
            ExitSelectMode();
        }, isLight, height: 28);
        pinPill.Opacity = hasSelection ? 1.0 : 0.45;
        Grid.SetColumn(pinPill, 2);
        grid.Children.Add(pinPill);

        var delPill = ModalChromeBuilder.CreatePillButton("Delete", false, () =>
        {
            if (!hasSelection) return;
            _historyService.RemoveMany(_selectedIds.ToList());
            ExitSelectMode();
        }, isLight, isDestructive: true, height: 28);
        delPill.Opacity = hasSelection ? 1.0 : 0.45;
        Grid.SetColumn(delPill, 4);
        grid.Children.Add(delPill);

        _footerHost.Child = grid;
        _footerHost.Visibility = Visibility.Visible;
    }

    private void RebuildBodyOnly(int slideDirection = 0)
    {
        bool isLight = EffectiveIsLight;
        _gridBuildGeneration++;
        _body.Children.Clear();
        _historyCards.Clear();
        _symbolRows.Clear();
        _jumpBindings.Clear();
        _jumpPanel = null;
        _jumpActivePill = null;
        _jumpPillTranslate = null;
        _activeJumpIdx = -1;

        if (_selectMode || _activeTab == "History")
        {
            _jumpHideTimer.Stop();
            _jumpVisible = false;
            _jumpHovering = false;
            _floatingJumpHost.BeginAnimation(OpacityProperty, null);
            _floatingJumpHost.Opacity = 0;
            _floatingJumpHost.IsHitTestVisible = false;
            _floatingJumpHost.Child = null;
            _floatingJumpHost.Visibility = Visibility.Collapsed;
            BuildHistoryTab(isLight);
            if (!_selectMode)
            {
                _footerHost.Child = null;
                _footerHost.Visibility = Visibility.Collapsed;
            }
        }
        else if (_activeTab == "Emoji")
        {
            _footerHost.Child = null;
            _footerHost.Visibility = Visibility.Collapsed;
            BuildGroupedGridTab("Emoji", SymbolCatalog.EmojiGroups, columns: 6, tileH: 44, fontSize: 18, isLight, fontFamily: "Segoe UI Emoji");
        }
        else if (_activeTab == "Kaomoji")
        {
            _footerHost.Child = null;
            _footerHost.Visibility = Visibility.Collapsed;
            BuildGroupedGridTab("Kaomoji", SymbolCatalog.KaomojiGroups, columns: 2, tileH: 36, fontSize: 11.5, isLight);
        }
        else
        {
            _footerHost.Child = null;
            _footerHost.Visibility = Visibility.Collapsed;
            BuildGroupedGridTab("Symbols", SymbolCatalog.SymbolGroups, columns: 7, tileH: 38, fontSize: 14, isLight);
        }

        PlayTabBodyTransition(slideDirection);
    }

    private void BuildHistoryTab(bool isLight)
    {
        var entries = _historyService.Entries.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(_searchQuery))
        {
            string q = _searchQuery.Trim();
            entries = entries.Where(e =>
                e.Preview.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Text.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.FilePaths.Any(p => p.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        var list = entries.ToList();
        if (list.Count == 0)
        {
            _body.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(_searchQuery)
                    ? "Copy text, images, or files to build history"
                    : "No matching items",
                Foreground = ModalChromeBuilder.TextMuted(isLight),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 56, 0, 0)
            });
            return;
        }

        bool safePaste = SettingsService.Current.Clipboard.SafePasteConfirmation;
        var idleBg = ModalChromeBuilder.SurfaceRow(isLight);
        var hoverBg = ModalChromeBuilder.SurfaceHover(isLight);
        var selBg = ModalChromeBuilder.SelectedRowSurface(isLight);
        var selBorder = ModalChromeBuilder.SelectedRowBorder(isLight);
        var normalBorder = ModalChromeBuilder.GlassCardRim(isLight);

        foreach (var entry in list)
        {
            bool isSelected = _selectMode && _selectedIds.Contains(entry.Id);
            var captured = entry;

            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = isSelected ? selBg : idleBg,
                BorderBrush = isSelected ? selBorder : normalBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 8, 9, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand
            };

            var outer = new StackPanel();
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Visual-first left badge/thumbnail (34x34)
            var visual = BuildEntryVisual(entry, isLight);
            visual.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(visual, 0);
            row.Children.Add(visual);

            // Title + meta (or inline text editor)
            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            if (!_selectMode && _editingId == entry.Id && entry.Kind == ClipboardEntryKind.Text)
            {
                var editBox = new TextBox
                {
                    Text = entry.Text,
                    FontSize = 11,
                    Foreground = ModalChromeBuilder.TextPrimary(isLight),
                    CaretBrush = ModalChromeBuilder.TextPrimary(isLight),
                    Background = ModalChromeBuilder.SurfaceHover(isLight),
                    BorderBrush = ModalChromeBuilder.SelectedRowBorder(isLight),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(5, 2, 5, 2),
                    AcceptsReturn = false
                };
                editBox.Loaded += (_, _) => { editBox.Focus(); editBox.SelectAll(); };
                void CommitEdit()
                {
                    if (_editingId != captured.Id) return;
                    _editingId = null;
                    _pendingFocusEntryId = captured.Id;
                    if (_historyService.UpdateText(captured.Id, editBox.Text))
                    {
                        ShowToast("Updated", "Item saved");
                    }
                    else
                    {
                        RebuildBodyOnly();
                    }
                }
                editBox.KeyDown += (_, ke) =>
                {
                    if (ke.Key == Key.Enter) { ke.Handled = true; CommitEdit(); }
                    else if (ke.Key == Key.Escape) { ke.Handled = true; _editingId = null; RebuildBodyOnly(); }
                };
                editBox.LostFocus += (_, _) => CommitEdit();
                editBox.MouseLeftButtonDown += (_, me) => me.Handled = true;
                textStack.Children.Add(editBox);
            }
            else
            {
                textStack.Children.Add(new TextBlock
                {
                    Text = entry.Preview,
                    Foreground = ModalChromeBuilder.TextPrimary(isLight),
                    FontSize = 11,
                    FontWeight = entry.IsHexColor ? FontWeights.SemiBold : FontWeights.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            textStack.Children.Add(new TextBlock
            {
                Text = entry.MetaLine,
                Foreground = ModalChromeBuilder.TextMuted(isLight),
                FontSize = 9.5,
                Margin = new Thickness(0, 2, 0, 0)
            });

            Grid.SetColumn(textStack, 1);
            row.Children.Add(textStack);

            // Right control: CheckCircle in Select Mode, 3-dot More button in Normal Mode
            Border? moreBtn = null;
            if (_selectMode)
            {
                var check = ModalChromeBuilder.CreateCheckCircle(isSelected, isLight, 20);
                Grid.SetColumn(check, 2);
                row.Children.Add(check);
            }
            else
            {
                moreBtn = ModalChromeBuilder.CreateMoreDotsButton(trigger => OpenEntryMenu(trigger, captured, isLight), isLight, 24);
                Grid.SetColumn(moreBtn, 2);
                row.Children.Add(moreBtn);
            }

            outer.Children.Add(row);

            // Always-expand inline accordion for multi-file batches
            if (!_selectMode && entry.IsMultiFile && _expandedMultiId == entry.Id)
            {
                outer.Children.Add(BuildMultiFileAccordion(captured, isLight));
            }
            // Inline Safe Paste confirmation bar for single items
            else if (!_selectMode && !entry.IsMultiFile && safePaste && _pendingConfirmId == entry.Id)
            {
                var confirmRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 8, 0, 0)
                };
                var cancelBtn = ModalChromeBuilder.CreatePillButton("Cancel", false, () =>
                {
                    _pendingConfirmId = null;
                    RebuildBodyOnly();
                }, isLight, height: 24);
                cancelBtn.Margin = new Thickness(0, 0, 6, 0);
                var pasteBtn = ModalChromeBuilder.CreatePillButton("Paste", true, () =>
                {
                    _pendingConfirmId = null;
                    ExecutePasteEntry(captured);
                }, isLight, height: 24);
                confirmRow.Children.Add(cancelBtn);
                confirmRow.Children.Add(pasteBtn);
                outer.Children.Add(confirmRow);
            }

            card.Child = outer;
            card.MouseEnter += (_, _) => { if (!isSelected) card.Background = hoverBg; };
            card.MouseLeave += (_, _) => { if (!isSelected) card.Background = idleBg; };

            if (_editingId != entry.Id)
            {
                KeyboardNavHelper.AttachFocusRing(card, isLight, cornerRadius: 12, outset: 1.2, accessibleName: captured.Preview);
                card.GotKeyboardFocus += (_, _) =>
                {
                    if (KeyboardNavHelper.IsKeyboardMode)
                    {
                        SmoothScrollHelper.EnsureVisible(_scroll, card, _selectMode ? 12 : 58, 14);
                    }
                };
                card.MouseLeftButtonUp += (_, e) =>
                {
                    if (!_selectMode && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                    {
                        _selectMode = true;
                        _expandedMultiId = null;
                        _selectedIds.Clear();
                        _selectedIds.Add(captured.Id);
                        Rebuild();
                        e.Handled = true;
                        return;
                    }

                    ActivateHistoryCard(captured, safePaste, fromKeyboard: false);
                    if (_selectMode) e.Handled = true;
                };
            }

            _historyCards.Add((card, captured, moreBtn));
            _body.Children.Add(card);
        }

        if (_pendingFocusEntryId is string focusId)
        {
            _pendingFocusEntryId = null;
            var match = _historyCards.FirstOrDefault(c => c.Entry.Id == focusId).Card;
            if (match is not null && KeyboardNavHelper.IsKeyboardMode)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () => KeyboardNavHelper.FocusByKeyboard(match));
            }
        }
    }

    private UIElement BuildMultiFileAccordion(ClipboardEntry entry, bool isLight)
    {
        var wrap = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        wrap.MouseLeftButtonUp += (_, e) => e.Handled = true;
        wrap.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(0, 0, 0, 6),
            Background = new SolidColorBrush(isLight
                ? Color.FromArgb(0x18, 0x11, 0x11, 0x16)
                : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF))
        });

        var listStack = new StackPanel();
        var subHover = ModalChromeBuilder.SurfaceHover(isLight);
        var fgPrimary = ModalChromeBuilder.TextPrimary(isLight);
        var fgMuted = ModalChromeBuilder.TextMuted(isLight);
        var folderAccent = new SolidColorBrush(isLight ? Color.FromRgb(0xD9, 0x77, 0x06) : Color.FromRgb(0xFB, 0xBF, 0x24));

        foreach (string path in entry.FilePaths)
        {
            string capturedPath = path;
            bool isDir = Directory.Exists(path);
            string displayName = ClipboardEntry.GetDisplayFileName(path);
            string rightMeta = isDir ? "Folder" : TryFormatFileSize(path);

            var subRow = new Border
            {
                Height = 27,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(6, 0, 8, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = $"{path}\nClick to copy"
            };

            var subGrid = new Grid();
            subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var ico = LucideIcons.Create(
                isDir ? LucideIcons.Folder : LucideIcons.FileIcon,
                12.5,
                isDir ? folderAccent : ModalChromeBuilder.TextSecondary(isLight),
                isDir ? 1.6 : 1.8,
                filled: isDir);
            ico.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(ico, 0);
            subGrid.Children.Add(ico);

            var nameTb = new TextBlock
            {
                Text = displayName,
                Foreground = fgPrimary,
                FontSize = 10.5,
                FontWeight = FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 8, 0)
            };
            Grid.SetColumn(nameTb, 1);
            subGrid.Children.Add(nameTb);

            if (!string.IsNullOrEmpty(rightMeta))
            {
                var metaTb = new TextBlock
                {
                    Text = rightMeta,
                    Foreground = fgMuted,
                    FontSize = 9.5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(metaTb, 2);
                subGrid.Children.Add(metaTb);
            }

            subRow.Child = subGrid;
            subRow.MouseEnter += (_, _) => subRow.Background = subHover;
            subRow.MouseLeave += (_, _) => subRow.Background = Brushes.Transparent;
            void CopySingleSubFile()
            {
                if (_historyService.CopySingleFilePath(capturedPath))
                {
                    ShowToast("Copied", displayName);
                }
                else
                {
                    ShowToast("File not found", displayName);
                }
            }
            subRow.MouseLeftButtonDown += (_, e) => e.Handled = true;
            subRow.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                CopySingleSubFile();
            };
            KeyboardNavHelper.MakeInteractive(subRow, CopySingleSubFile, isLight, accessibleName: displayName, cornerRadius: 7, outset: 0.5);
            listStack.Children.Add(subRow);
        }

        var subScroll = new ScrollViewer
        {
            MaxHeight = 140,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            FocusVisualStyle = null,
            Content = listStack
        };
        wrap.Children.Add(subScroll);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };
        footer.MouseLeftButtonDown += (_, e) => e.Handled = true;
        footer.MouseLeftButtonUp += (_, e) => e.Handled = true;

        var copyAllBtn = ModalChromeBuilder.CreatePillButton("Copy all", false, () =>
        {
            if (_historyService.CopyEntryOnly(entry))
            {
                ShowToast("Copied", $"{entry.FilePaths.Count} items");
            }
            else
            {
                ShowToast("Files not found");
            }
        }, isLight, height: 24);
        copyAllBtn.Margin = new Thickness(0, 0, 6, 0);

        var pasteAllBtn = ModalChromeBuilder.CreatePillButton("Paste all", true, () =>
        {
            _expandedMultiId = null;
            ExecutePasteEntry(entry);
        }, isLight, height: 24);

        footer.Children.Add(copyAllBtn);
        footer.Children.Add(pasteAllBtn);
        wrap.Children.Add(footer);
        return wrap;
    }

    private static string TryFormatFileSize(string path)
    {
        try
        {
            return File.Exists(path) ? ClipboardEntry.FormatBytes(new FileInfo(path).Length) : "Missing";
        }
        catch
        {
            return string.Empty;
        }
    }

    private void OpenEntryMenu(Border trigger, ClipboardEntry entry, bool isLight)
    {
        var actions = new List<GlassMenuItem>
        {
            new(entry.IsPinned ? "Unpin" : "Pin", LucideIcons.Pin, () => _historyService.TogglePin(entry.Id)),
            new(entry.IsMultiFile ? "Copy all" : "Copy", LucideIcons.Copy, () =>
            {
                if (_historyService.CopyEntryOnly(entry)) ShowToast("Copied", entry.Preview);
                else ShowToast("Item unavailable", entry.Preview);
            })
        };

        if (entry.Kind == ClipboardEntryKind.Image)
        {
            if (_onOpenPreview is not null)
            {
                actions.Add(new("Preview", LucideIcons.Scan, () =>
                {
                    var bmp = ShellIconHelper.TryLoadFullImage(entry.ImagePath);
                    if (bmp is not null)
                    {
                        HideSmooth();
                        _onOpenPreview(bmp);
                    }
                }, IsAccentIcon: true));
            }

            if (_dropperService is not null)
            {
                actions.Add(new("Send to Dropper", LucideIcons.Upload, () =>
                {
                    var bmp = ShellIconHelper.TryLoadFullImage(entry.ImagePath);
                    if (bmp is not null)
                    {
                        var added = _dropperService.AddBitmapImage(bmp, Path.GetFileName(entry.ImagePath));
                        ShowToast(added is not null ? "Sent to Dropper" : "Dropper full", added?.FileName);
                    }
                }));
            }

            actions.Add(new("Save as\u2026", LucideIcons.Download, () => SaveImageEntryAs(entry)));
        }
        else if (entry.Kind == ClipboardEntryKind.Text)
        {
            if (entry.TryParseColor(out var col))
            {
                actions.Add(new("Copy RGB", LucideIcons.Copy, () =>
                {
                    string rgb = $"rgb({col.R}, {col.G}, {col.B})";
                    if (_historyService.CopyPlainText(rgb)) ShowToast("Copied RGB", rgb);
                }));
                actions.Add(new("Copy HSL", LucideIcons.Copy, () =>
                {
                    string hsl = FormatHsl(col);
                    if (_historyService.CopyPlainText(hsl)) ShowToast("Copied HSL", hsl);
                }));
            }
            else if (entry.IsLink)
            {
                actions.Add(new("Open link", LucideIcons.ExternalLink, () =>
                {
                    try { Process.Start(new ProcessStartInfo(entry.Text.Trim()) { UseShellExecute = true }); } catch { }
                }, IsAccentIcon: true));
            }
            else
            {
                actions.Add(new("Plain text", LucideIcons.TypeIcon, () =>
                {
                    string clean = entry.Text.Trim();
                    if (_historyService.CopyPlainText(clean)) ShowToast("Copied plain text", entry.Preview);
                }));
                actions.Add(new("Edit", LucideIcons.Pencil, () =>
                {
                    _editingId = entry.Id;
                    RebuildBodyOnly();
                }));
            }
        }
        else if (entry.Kind == ClipboardEntryKind.Files)
        {
            string? singlePath = entry.FilePaths.Count == 1 ? entry.FilePaths[0] : null;
            if (!string.IsNullOrWhiteSpace(singlePath))
            {
                actions.Add(new("Open", LucideIcons.ExternalLink, () =>
                {
                    if (!ShellIconHelper.OpenPathWithFallback(singlePath))
                    {
                        ShowToast("Could not open", ClipboardEntry.GetDisplayFileName(singlePath));
                    }
                }, IsAccentIcon: true));

                actions.Add(new("Show in Explorer", LucideIcons.Folder, () =>
                {
                    try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{singlePath}\"") { UseShellExecute = true }); } catch { }
                }));
            }
            else if (entry.IsMultiFile)
            {
                bool isOpen = _expandedMultiId == entry.Id;
                actions.Add(new(isOpen ? "Hide files" : "View files", LucideIcons.Eye, () =>
                {
                    _expandedMultiId = isOpen ? null : entry.Id;
                    RebuildBodyOnly();
                }, IsAccentIcon: true));
            }

            actions.Add(new(entry.IsMultiFile ? "Copy paths" : "Copy path", LucideIcons.Link2, () =>
            {
                string joined = string.Join(Environment.NewLine, entry.FilePaths);
                if (_historyService.CopyPlainText(joined))
                {
                    ShowToast(entry.IsMultiFile ? "Copied paths" : "Copied path", entry.Preview);
                }
            }));

            if (_dropperService is not null)
            {
                actions.Add(new("Send to Dropper", LucideIcons.Upload, () =>
                {
                    var res = _dropperService.AddFiles(entry.FilePaths);
                    ShowToast(res.Added > 0 ? "Sent to Dropper" : "Could not add", res.Added > 0 ? $"{res.Added} item(s)" : null);
                }));
            }
        }

        actions.Add(new("Select", LucideIcons.CheckCircle, () =>
        {
            _selectMode = true;
            _selectedIds.Clear();
            _selectedIds.Add(entry.Id);
            Rebuild();
        }));

        actions.Add(new("Delete", LucideIcons.Trash2, () => _historyService.Remove(entry.Id), IsDestructive: true, SeparatorBefore: true));

        _activeMenu = ModalChromeBuilder.ShowGlassContextMenu(trigger, actions, isLight);
    }

    private static Border BuildEntryVisual(ClipboardEntry entry, bool isLight)
    {
        const double size = 34;
        var box = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (entry.Kind == ClipboardEntryKind.Image)
        {
            var thumb = ShellIconHelper.TryLoadImageThumbnail(entry.ImagePath, 96);
            box.Background = ModalChromeBuilder.SurfaceHover(isLight);
            if (thumb is not null)
            {
                box.Clip = new RectangleGeometry(new Rect(0, 0, size, size), 8, 8);
                box.Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill };
            }
            else
            {
                box.Child = LucideIcons.Create(LucideIcons.ImageIcon, 16, ModalChromeBuilder.TextSecondary(isLight), 1.8);
            }
            return box;
        }

        if (entry.Kind == ClipboardEntryKind.Files)
        {
            if (entry.IsMultiFile)
            {
                return BuildMultiFileBadge(entry.FilePaths.Count, isLight);
            }

            string first = entry.FilePaths.FirstOrDefault() ?? string.Empty;
            bool isDir = entry.SingleIsDirectory || Directory.Exists(first);

            // Single image file copied from Explorer -> crisp visual thumbnail
            if (!isDir && ShellIconHelper.IsImageFile(first))
            {
                var thumb = ShellIconHelper.TryLoadImageThumbnail(first, 96);
                if (thumb is not null)
                {
                    box.Background = ModalChromeBuilder.SurfaceHover(isLight);
                    box.Clip = new RectangleGeometry(new Rect(0, 0, size, size), 8, 8);
                    box.Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill };
                    return box;
                }
            }

            // Single folder -> warm amber badge matching ClipboardPod · Files
            if (isDir)
            {
                box.Background = new SolidColorBrush(isLight
                    ? Color.FromArgb(0x24, 0xD9, 0x77, 0x06)
                    : Color.FromArgb(0x26, 0xFB, 0xBF, 0x24));
                box.BorderBrush = new SolidColorBrush(isLight
                    ? Color.FromArgb(0x40, 0xD9, 0x77, 0x06)
                    : Color.FromArgb(0x40, 0xFB, 0xBF, 0x24));
                box.BorderThickness = new Thickness(1);
                var amber = new SolidColorBrush(isLight ? Color.FromRgb(0xD9, 0x77, 0x06) : Color.FromRgb(0xFB, 0xBF, 0x24));
                box.Child = LucideIcons.Create(LucideIcons.Folder, 16, amber, 1.4, filled: true);
                return box;
            }

            // Single non-image file -> extension-tinted document badge
            var (bgCol, borderCol, iconCol) = ResolveFileBadgePalette(first, isLight);
            box.Background = new SolidColorBrush(bgCol);
            box.BorderBrush = new SolidColorBrush(borderCol);
            box.BorderThickness = new Thickness(1);
            box.Child = LucideIcons.Create(LucideIcons.FileIcon, 16, new SolidColorBrush(iconCol), 1.8);
            return box;
        }

        if (entry.TryParseColor(out var color))
        {
            box.Background = new SolidColorBrush(color);
            box.BorderBrush = ModalChromeBuilder.GlassCardRim(isLight);
            box.BorderThickness = new Thickness(1);
            return box;
        }

        if (entry.IsLink)
        {
            box.Background = new SolidColorBrush(isLight
                ? Color.FromArgb(0x22, 0x25, 0x63, 0xEB)
                : Color.FromArgb(0x2B, 0x3B, 0x82, 0xF6));
            box.Child = LucideIcons.Create(LucideIcons.ArrowUpRight, 15, new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)), 2.2);
            return box;
        }

        // Default text "Aa" badge
        box.Background = ModalChromeBuilder.SurfaceHover(isLight);
        box.Child = new TextBlock
        {
            Text = "Aa",
            Foreground = ModalChromeBuilder.TextSecondary(isLight),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        return box;
    }

    private static Border BuildMultiFileBadge(int count, bool isLight)
    {
        var canvas = new Canvas { Width = 32, Height = 32 };

        var backDoc = new Border
        {
            Width = 12,
            Height = 14,
            CornerRadius = new CornerRadius(2.5),
            Background = new SolidColorBrush(isLight
                ? Color.FromArgb(0x20, 0x11, 0x11, 0x16)
                : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(isLight
                ? Color.FromArgb(0x45, 0x11, 0x11, 0x16)
                : Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1)
        };
        Canvas.SetLeft(backDoc, 12);
        Canvas.SetTop(backDoc, 6);
        canvas.Children.Add(backDoc);

        var frontDoc = new Border
        {
            Width = 13,
            Height = 15,
            CornerRadius = new CornerRadius(2.5),
            Background = new SolidColorBrush(isLight
                ? Color.FromArgb(0xF0, 0xF8, 0xFA, 0xFC)
                : Color.FromArgb(0xE6, 0x1E, 0x29, 0x3B)),
            BorderBrush = new SolidColorBrush(isLight
                ? Color.FromRgb(0x25, 0x63, 0xEB)
                : Color.FromRgb(0x93, 0xC5, 0xFD)),
            BorderThickness = new Thickness(1.2)
        };
        Canvas.SetLeft(frontDoc, 7);
        Canvas.SetTop(frontDoc, 10);
        canvas.Children.Add(frontDoc);

        string badgeText = count > 99 ? "99+" : count.ToString();
        var countPill = new Border
        {
            MinWidth = 14,
            Height = 14,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(3, 0, 3, 0),
            Background = new SolidColorBrush(ModalChromeBuilder.SelectionBlue),
            Child = new TextBlock
            {
                Text = badgeText,
                Foreground = Brushes.White,
                FontSize = 8.5,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Canvas.SetRight(countPill, 1);
        Canvas.SetBottom(countPill, 1);
        canvas.Children.Add(countPill);

        return new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(isLight
                ? Color.FromArgb(0x1E, 0x25, 0x63, 0xEB)
                : Color.FromArgb(0x22, 0x60, 0xA5, 0xFA)),
            BorderBrush = new SolidColorBrush(isLight
                ? Color.FromArgb(0x36, 0x25, 0x63, 0xEB)
                : Color.FromArgb(0x3B, 0x60, 0xA5, 0xFA)),
            BorderThickness = new Thickness(1),
            Child = canvas
        };
    }

    private static (Color Bg, Color Border, Color Icon) ResolveFileBadgePalette(string path, bool isLight)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".pdf" or ".ppt" or ".pptx" => isLight
                ? (Color.FromArgb(0x22, 0xDC, 0x26, 0x26), Color.FromArgb(0x3B, 0xDC, 0x26, 0x26), Color.FromRgb(0xDC, 0x26, 0x26))
                : (Color.FromArgb(0x24, 0xF8, 0x71, 0x71), Color.FromArgb(0x3D, 0xF8, 0x71, 0x71), Color.FromRgb(0xFC, 0xA5, 0xA5)),
            ".doc" or ".docx" or ".txt" or ".md" or ".cs" or ".ts" or ".js" or ".py" or ".json" or ".xml" or ".html" or ".css" or ".xaml" => isLight
                ? (Color.FromArgb(0x20, 0x25, 0x63, 0xEB), Color.FromArgb(0x38, 0x25, 0x63, 0xEB), Color.FromRgb(0x25, 0x63, 0xEB))
                : (Color.FromArgb(0x24, 0x60, 0xA5, 0xFA), Color.FromArgb(0x3D, 0x60, 0xA5, 0xFA), Color.FromRgb(0x93, 0xC5, 0xFD)),
            ".xls" or ".xlsx" or ".csv" => isLight
                ? (Color.FromArgb(0x20, 0x05, 0x96, 0x69), Color.FromArgb(0x38, 0x05, 0x96, 0x69), Color.FromRgb(0x05, 0x96, 0x69))
                : (Color.FromArgb(0x24, 0x34, 0xD3, 0x99), Color.FromArgb(0x3D, 0x34, 0xD3, 0x99), Color.FromRgb(0x6E, 0xE7, 0xB7)),
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".exe" or ".msi" => isLight
                ? (Color.FromArgb(0x22, 0xD9, 0x77, 0x06), Color.FromArgb(0x3B, 0xD9, 0x77, 0x06), Color.FromRgb(0xD9, 0x77, 0x06))
                : (Color.FromArgb(0x24, 0xFB, 0xBF, 0x24), Color.FromArgb(0x3D, 0xFB, 0xBF, 0x24), Color.FromRgb(0xFD, 0xE6, 0x8A)),
            ".mp4" or ".mkv" or ".mov" or ".avi" or ".mp3" or ".wav" or ".flac" => isLight
                ? (Color.FromArgb(0x20, 0x7C, 0x3A, 0xED), Color.FromArgb(0x38, 0x7C, 0x3A, 0xED), Color.FromRgb(0x7C, 0x3A, 0xED))
                : (Color.FromArgb(0x24, 0xA7, 0x8B, 0xFA), Color.FromArgb(0x3D, 0xA7, 0x8B, 0xFA), Color.FromRgb(0xC4, 0xB5, 0xFD)),
            _ => isLight
                ? (Color.FromArgb(0x16, 0x11, 0x11, 0x16), Color.FromArgb(0x26, 0x11, 0x11, 0x16), Color.FromRgb(0x47, 0x55, 0x69))
                : (Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), Color.FromRgb(0xCB, 0xD5, 0xE1))
        };
    }

    private void SaveImageEntryAs(ClipboardEntry entry)
    {
        var bmp = ShellIconHelper.TryLoadFullImage(entry.ImagePath);
        if (bmp is null) return;

        var dlg = new SaveFileDialog
        {
            Title = "Save Image As",
            FileName = Path.GetFileName(entry.ImagePath),
            Filter = "PNG Image (*.png)|*.png|JPEG Image (*.jpg)|*.jpg|Bitmap (*.bmp)|*.bmp",
            DefaultExt = ".png"
        };
        if (dlg.ShowDialog(this) != true) return;

        BitmapEncoder encoder = Path.GetExtension(dlg.FileName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 92 },
            ".bmp" => new BmpBitmapEncoder(),
            _ => new PngBitmapEncoder()
        };
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(dlg.FileName))
        {
            encoder.Save(fs);
        }
        ShowToast("Image saved", Path.GetFileName(dlg.FileName));
    }

    private void BuildGroupedGridTab(
        string tabName, SymbolGroup[] allGroups, int columns, double tileH, double fontSize, bool isLight, string? fontFamily = null)
    {
        bool isUnfiltered = string.IsNullOrWhiteSpace(_searchQuery);
        bool isSolid = string.Equals(SettingsService.Current.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);
        var cacheKey = (tabName, isLight, isSolid);

        // Instant <1ms swap when revisiting an unfiltered tab in the same theme
        if (isUnfiltered && _gridTabCache.TryGetValue(cacheKey, out var cached))
        {
            if (cached.Container.Parent is Panel oldParent)
            {
                oldParent.Children.Remove(cached.Container);
            }
            _body.Children.Add(cached.Container);
            _symbolRows.AddRange(cached.SymbolRows);
            _jumpBindings = cached.JumpBindings;
            _jumpPanel = cached.JumpPanel;
            _jumpActivePill = cached.JumpActivePill;
            _jumpPillTranslate = cached.JumpPillTranslate;
            AttachJumpOverlayVisual(cached.JumpPillVisual, isLight);

            if (!cached.IsComplete)
            {
                ContinueProgressiveGroups(cached, allGroups, columns, tileH, fontSize, isLight, fontFamily, _gridBuildGeneration);
            }
            return;
        }

        var groups = SymbolCatalog.FilterGroups(allGroups, _searchQuery);
        if (groups.Length == 0)
        {
            HideJumpOverlayCompletely();
            _body.Children.Add(new TextBlock
            {
                Text = "No matching items",
                Foreground = ModalChromeBuilder.TextMuted(isLight),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 56, 0, 0)
            });
            return;
        }

        // Shared frozen brushes across all grid cells for minimal allocation & fast rendering
        var idle = ModalChromeBuilder.SurfaceRow(isLight);
        idle.Freeze();
        var hover = ModalChromeBuilder.SurfaceHover(isLight);
        hover.Freeze();
        var rim = ModalChromeBuilder.GlassCardRim(isLight);
        rim.Freeze();
        var fgPrimary = ModalChromeBuilder.TextPrimary(isLight);
        fgPrimary.Freeze();
        var fgMuted = ModalChromeBuilder.TextMuted(isLight);
        fgMuted.Freeze();
        FontFamily? ff = fontFamily is not null ? new FontFamily(fontFamily) : null;

        var container = new StackPanel();
        var rowsStore = new List<List<(Border Cell, string Symbol)>>();
        var anchors = new List<(SymbolGroup Group, FrameworkElement Header)>(groups.Length);

        // Pre-create lightweight section slots so scroll anchors and category jump pill work immediately
        var groupSlots = new Border[groups.Length];
        for (int gIdx = 0; gIdx < groups.Length; gIdx++)
        {
            var group = groups[gIdx];
            var header = new TextBlock
            {
                Text = group.Name,
                Foreground = fgMuted,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(2, gIdx == 0 ? 0 : 10, 0, 5)
            };
            container.Children.Add(header);
            anchors.Add((group, header));

            var slot = new Border();
            groupSlots[gIdx] = slot;
            container.Children.Add(slot);
        }

        void PopulateGroup(int gIdx, bool syncWindowRows)
        {
            var group = groups[gIdx];
            var grid = new UniformGrid
            {
                Columns = columns,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(-3, 0, -3, 0)
            };

            List<(Border Cell, string Symbol)>? curRow = null;
            for (int itemIdx = 0; itemIdx < group.Items.Length; itemIdx++)
            {
                var sym = group.Items[itemIdx];
                if (itemIdx % columns == 0)
                {
                    curRow = new List<(Border, string)>(columns);
                    rowsStore.Add(curRow);
                    if (syncWindowRows) _symbolRows.Add(curRow);
                }

                var tb = new TextBlock
                {
                    Text = sym,
                    Foreground = fgPrimary,
                    FontSize = fontSize,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                if (ff is not null) tb.FontFamily = ff;

                var cell = new Border
                {
                    Height = tileH,
                    CornerRadius = new CornerRadius(10),
                    Margin = new Thickness(3),
                    Background = idle,
                    BorderBrush = rim,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = tb
                };

                string picked = sym;
                cell.MouseEnter += (_, _) => cell.Background = hover;
                cell.MouseLeave += (_, _) => cell.Background = idle;
                cell.MouseLeftButtonUp += (_, _) => ExecutePasteSymbol(picked);
                KeyboardNavHelper.MakeInteractive(cell, () => ExecutePasteSymbol(picked), isLight, accessibleName: picked, cornerRadius: 10, outset: 1.0);
                cell.GotKeyboardFocus += (_, _) =>
                {
                    if (KeyboardNavHelper.IsKeyboardMode)
                    {
                        SmoothScrollHelper.EnsureVisible(_scroll, cell, 58, 54);
                    }
                };
                curRow!.Add((cell, picked));
                grid.Children.Add(cell);
            }

            groupSlots[gIdx].Child = grid;
        }

        // Build Group 0 synchronously (< 4ms) so the visible viewport renders on frame 0 with zero stutter
        PopulateGroup(0, syncWindowRows: true);
        _body.Children.Add(container);

        // Build jump overlay pill
        Border? jumpPillVisual = BuildJumpPill(anchors, isLight, isSolid, hover, ff, out var jumpBindings, out var jumpPanel, out var jumpActivePill, out var jumpTranslate);
        _jumpBindings = jumpBindings;
        _jumpPanel = jumpPanel;
        _jumpActivePill = jumpActivePill;
        _jumpPillTranslate = jumpTranslate;
        AttachJumpOverlayVisual(jumpPillVisual, isLight);

        if (isUnfiltered)
        {
            var entry = new CachedGridTab
            {
                Container = container,
                SymbolRows = rowsStore,
                JumpBindings = jumpBindings,
                JumpPillVisual = jumpPillVisual,
                JumpPanel = jumpPanel,
                JumpActivePill = jumpActivePill,
                JumpPillTranslate = jumpTranslate,
                NextGroupIndex = 1,
                IsComplete = groups.Length <= 1
            };
            _gridTabCache[cacheKey] = entry;

            if (!entry.IsComplete)
            {
                StreamRemainingGroups(entry, groups, groupSlots, PopulateGroup, _gridBuildGeneration);
            }
        }
        else
        {
            for (int gIdx = 1; gIdx < groups.Length; gIdx++)
            {
                PopulateGroup(gIdx, syncWindowRows: true);
            }
        }
    }

    private void ContinueProgressiveGroups(
        CachedGridTab entry, SymbolGroup[] allGroups, int columns, double tileH, double fontSize,
        bool isLight, string? fontFamily, int generation)
    {
        if (entry.IsComplete) return;

        // Collect pre-created Border slots inside cached container
        var slots = entry.Container.Children.OfType<Border>().ToArray();
        if (slots.Length != allGroups.Length)
        {
            entry.IsComplete = true;
            return;
        }

        var idle = ModalChromeBuilder.SurfaceRow(isLight);
        idle.Freeze();
        var hover = ModalChromeBuilder.SurfaceHover(isLight);
        hover.Freeze();
        var rim = ModalChromeBuilder.GlassCardRim(isLight);
        rim.Freeze();
        var fgPrimary = ModalChromeBuilder.TextPrimary(isLight);
        fgPrimary.Freeze();
        FontFamily? ff = fontFamily is not null ? new FontFamily(fontFamily) : null;

        void Populate(int gIdx, bool syncWindowRows)
        {
            var group = allGroups[gIdx];
            var grid = new UniformGrid
            {
                Columns = columns,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(-3, 0, -3, 0)
            };

            List<(Border Cell, string Symbol)>? curRow = null;
            for (int itemIdx = 0; itemIdx < group.Items.Length; itemIdx++)
            {
                var sym = group.Items[itemIdx];
                if (itemIdx % columns == 0)
                {
                    curRow = new List<(Border, string)>(columns);
                    entry.SymbolRows.Add(curRow);
                    if (syncWindowRows) _symbolRows.Add(curRow);
                }

                var tb = new TextBlock
                {
                    Text = sym,
                    Foreground = fgPrimary,
                    FontSize = fontSize,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                if (ff is not null) tb.FontFamily = ff;

                var cell = new Border
                {
                    Height = tileH,
                    CornerRadius = new CornerRadius(10),
                    Margin = new Thickness(3),
                    Background = idle,
                    BorderBrush = rim,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = tb
                };
                string picked = sym;
                cell.MouseEnter += (_, _) => cell.Background = hover;
                cell.MouseLeave += (_, _) => cell.Background = idle;
                cell.MouseLeftButtonUp += (_, _) => ExecutePasteSymbol(picked);
                KeyboardNavHelper.MakeInteractive(cell, () => ExecutePasteSymbol(picked), isLight, accessibleName: picked, cornerRadius: 10, outset: 1.0);
                cell.GotKeyboardFocus += (_, _) =>
                {
                    if (KeyboardNavHelper.IsKeyboardMode)
                    {
                        SmoothScrollHelper.EnsureVisible(_scroll, cell, 58, 54);
                    }
                };
                curRow!.Add((cell, picked));
                grid.Children.Add(cell);
            }
            slots[gIdx].Child = grid;
        }

        StreamRemainingGroups(entry, allGroups, slots, Populate, generation);
    }

    private void StreamRemainingGroups(
        CachedGridTab entry, SymbolGroup[] groups, Border[] slots, Action<int, bool> populateGroup, int generation)
    {
        void StepNext()
        {
            if (entry.IsComplete || entry.NextGroupIndex >= groups.Length)
            {
                entry.IsComplete = true;
                return;
            }

            bool isStillActive = generation == _gridBuildGeneration;
            int idx = entry.NextGroupIndex++;
            if (slots[idx].Child is null)
            {
                populateGroup(idx, isStillActive);
            }

            if (entry.NextGroupIndex >= groups.Length)
            {
                entry.IsComplete = true;
                return;
            }

            if (isStillActive)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, StepNext);
            }
        }

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, StepNext);
    }

    private void HideJumpOverlayCompletely()
    {
        _jumpHideTimer.Stop();
        _jumpVisible = false;
        _jumpHovering = false;
        _floatingJumpHost.BeginAnimation(OpacityProperty, null);
        _floatingJumpHost.Opacity = 0;
        _floatingJumpHost.IsHitTestVisible = false;
        _floatingJumpHost.Child = null;
        _floatingJumpHost.Visibility = Visibility.Collapsed;
    }

    private void AttachJumpOverlayVisual(Border? jumpTrack, bool isLight)
    {
        if (jumpTrack is null)
        {
            HideJumpOverlayCompletely();
            return;
        }

        _jumpHideTimer.Stop();
        _jumpVisible = false;
        _jumpHovering = false;
        _floatingJumpHost.Child = jumpTrack;
        _floatingJumpHost.BeginAnimation(OpacityProperty, null);
        _jumpHostTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        _floatingJumpHost.Opacity = 0;
        _jumpHostTranslate.Y = 8;
        _floatingJumpHost.IsHitTestVisible = false;
        _floatingJumpHost.Visibility = Visibility.Visible;
        SetActiveJumpIndex(0, isLight, animate: false);
    }

    private Border? BuildJumpPill(
        List<(SymbolGroup Group, FrameworkElement Header)> anchors,
        bool isLight,
        bool isSolid,
        Brush hover,
        FontFamily? ff,
        out List<(FrameworkElement Header, Border PillBtn, TextBlock Label)> bindings,
        out StackPanel? panelOut,
        out Border? activePillOut,
        out TranslateTransform? translateOut)
    {
        bindings = [];
        panelOut = null;
        activePillOut = null;
        translateOut = null;

        if (anchors.Count <= 1) return null;

        var jumpTrack = new Border
        {
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(3),
            Background = isSolid
                ? ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight)
                : CreateTranslucentPillSurface(isLight),
            BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight),
            BorderThickness = new Thickness(1)
        };

        var jumpHost = new Grid { Height = 24 };
        var pillTranslate = new TranslateTransform(0, 0);
        var activePill = new Border
        {
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = ModalChromeBuilder.AccentFill(isLight),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            RenderTransform = pillTranslate
        };
        jumpHost.Children.Add(activePill);

        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var localBindings = bindings;
        for (int i = 0; i < anchors.Count; i++)
        {
            int idx = i;
            var (group, headerEl) = anchors[i];
            bool isWordBadge = group.JumpBadge.Length > 2;
            var lbl = new TextBlock
            {
                Text = group.JumpBadge,
                Foreground = ModalChromeBuilder.TextSecondary(isLight),
                FontSize = ff is not null ? 12.5 : (isWordBadge ? 10 : 11.5),
                FontWeight = FontWeights.Medium,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, ff is null && !isWordBadge ? 1 : 0)
            };
            if (ff is not null) lbl.FontFamily = ff;

            var btn = new Border
            {
                MinWidth = isWordBadge ? 36 : 26,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(isWordBadge ? 7 : 3, 0, isWordBadge ? 7 : 3, 0),
                Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = group.Name,
                Child = lbl
            };
            var targetHeader = headerEl;
            btn.MouseEnter += (_, _) =>
            {
                if (_activeJumpIdx != idx) btn.Background = hover;
            };
            btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
            btn.MouseLeftButtonDown += (_, e) => e.Handled = true;
            btn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _jumpClickGuardUntil = Environment.TickCount64 + 340;
                SetActiveJumpIndex(idx, EffectiveIsLight, animate: true);
                if (targetHeader.IsLoaded && _scrollStack.IsLoaded)
                {
                    var pt = targetHeader.TranslatePoint(new Point(0, 0), _scrollStack);
                    SmoothScrollHelper.ScrollToSmooth(_scroll, Math.Max(0, pt.Y - 54));
                }
            };
            localBindings.Add((targetHeader, btn, lbl));
            panel.Children.Add(btn);
        }

        panel.Loaded += (_, _) => SetActiveJumpIndex(_activeJumpIdx < 0 ? 0 : _activeJumpIdx, EffectiveIsLight, animate: false);
        jumpHost.Children.Add(panel);
        jumpTrack.Child = jumpHost;

        panelOut = panel;
        activePillOut = activePill;
        translateOut = pillTranslate;
        return jumpTrack;
    }

    private void SyncActiveJumpOnScroll()
    {
        if (Environment.TickCount64 < _jumpClickGuardUntil) return;
        if (_jumpBindings.Count == 0 || _floatingJumpHost.Visibility != Visibility.Visible || !_scrollStack.IsLoaded) return;
        double offset = _scroll.VerticalOffset + 64;
        int best = 0;
        for (int i = 0; i < _jumpBindings.Count; i++)
        {
            if (!_jumpBindings[i].Header.IsLoaded) continue;
            var pt = _jumpBindings[i].Header.TranslatePoint(new Point(0, 0), _scrollStack);
            if (pt.Y <= offset) best = i;
        }
        if (best != _activeJumpIdx)
        {
            SetActiveJumpIndex(best, EffectiveIsLight, animate: true);
        }
    }

    private void SetActiveJumpIndex(int idx, bool isLight, bool animate)
    {
        if (idx < 0 || idx >= _jumpBindings.Count) return;
        _activeJumpIdx = idx;

        var activeFg = ModalChromeBuilder.AccentText(isLight);
        var idleFg = ModalChromeBuilder.TextSecondary(isLight);
        for (int i = 0; i < _jumpBindings.Count; i++)
        {
            bool sel = i == idx;
            _jumpBindings[i].PillBtn.Background = Brushes.Transparent;
            _jumpBindings[i].Label.Foreground = sel ? activeFg : idleFg;
            _jumpBindings[i].Label.FontWeight = sel ? FontWeights.SemiBold : FontWeights.Medium;
        }

        if (_jumpActivePill is null || _jumpPillTranslate is null || _jumpPanel is null) return;
        var targetBtn = _jumpBindings[idx].PillBtn;
        if (!targetBtn.IsLoaded || !_jumpPanel.IsLoaded || targetBtn.ActualWidth <= 0) return;

        var dest = targetBtn.TranslatePoint(new Point(0, 0), _jumpPanel);
        if (animate && _jumpActivePill.ActualWidth > 0)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(175);
            _jumpPillTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dest.X, dur) { EasingFunction = ease });
            _jumpActivePill.BeginAnimation(WidthProperty, new DoubleAnimation(targetBtn.ActualWidth, dur) { EasingFunction = ease });
        }
        else
        {
            _jumpPillTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            _jumpActivePill.BeginAnimation(WidthProperty, null);
            _jumpPillTranslate.X = dest.X;
            _jumpActivePill.Width = targetBtn.ActualWidth;
        }
    }

    private static string FormatHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double h = 0, s, l = (max + min) / 2.0;
        double d = max - min;
        if (d > 1e-6)
        {
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (max == r) h = ((g - b) / d) + (g < b ? 6 : 0);
            else if (max == g) h = ((b - r) / d) + 2;
            else h = ((r - g) / d) + 4;
            h *= 60;
        }
        else
        {
            s = 0;
        }
        return $"hsl({(int)Math.Round(h)}, {(int)Math.Round(s * 100)}%, {(int)Math.Round(l * 100)}%)";
    }

    private async void ExecutePasteEntry(ClipboardEntry entry)
    {
        bool closeAfter = SettingsService.Current.Clipboard.CloseAfterPaste;
        if (closeAfter)
        {
            HideSmooth();
        }
        else if (_pendingConfirmId is not null || _expandedMultiId is not null)
        {
            _pendingConfirmId = null;
            _expandedMultiId = null;
            RebuildBodyOnly();
        }

        await _historyService.PasteEntryAsync(entry, _previousExternalHwnd);
        ShowToast("Pasted", entry.Preview);
    }

    private async void ExecutePasteSymbol(string symbol)
    {
        if (SettingsService.Current.Clipboard.CloseAfterPaste)
        {
            HideSmooth();
        }

        await _historyService.PasteTextAsync(symbol, _previousExternalHwnd);
        ShowToast("Inserted", symbol);
    }

    private void ShowToast(string title, string? body = null)
    {
        GlassToastWindow.ShowIfEnabled(
            SettingsService.Current,
            SettingsService.Current.Clipboard.Notification,
            title,
            body);
    }
}
