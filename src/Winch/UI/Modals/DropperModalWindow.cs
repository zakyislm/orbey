using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;
using Winch.Core.Settings;
using Winch.Core.Win32;
using Winch.Features.Dropper;
using Winch.UI.Theme;

namespace Winch.UI.Modals;

/// <summary>
/// Dropover-style Floating Glass Pod for staging files and folders.
/// Supports Empty, Single Item, Fanned Stack (drag all), Expanded List (3-dot actions menu), and Select Mode.
/// </summary>
public sealed class DropperModalWindow : GlassModalWindow
{
    private readonly DropperService _shelf;
    private readonly Border _shell = new();
    private readonly Grid _rootLayout = new();
    private readonly Border _headerHost = new();
    private readonly ContentControl _contentHost = new();
    private readonly Border _footerHost = new();

    private bool _expanded;
    private bool _selectMode;
    private bool _isDragHovering;
    private bool _canAcceptCurrentDrag;
    private int _lastLayoutMode = -1;
    private string? _renamingId;
    private readonly HashSet<string> _selectedIds = [];
    private System.Windows.Controls.Primitives.Popup? _activeMenu;
    private ScrollViewer? _listScroll;
    private readonly List<(Border Card, StagedFileItem Item, Border? MoreBtn)> _itemCards = [];
    private string? _pendingFocusItemId;

    // VSync window morph animation state (Pod <-> Expanded List <-> Select Mode)
    private bool _morphActive;
    private long _morphStartTimestamp;
    private double _morphStartW, _morphStartH, _morphStartLeft;
    private double _morphTargetW, _morphTargetH, _morphTargetLeft;
    private EventHandler? _morphRenderHandler;
    private const double MorphDurationSec = 0.21;

    private Point _dragStart;
    private bool _isDragPrimed;

    public static bool IsInternalDragOut { get; private set; }
    public bool AutoOpenedByDrag { get; set; }
    public bool DroppedDuringAutoOpen { get; set; }

    public DropperModalWindow(SettingsService settingsService, DropperService shelf, Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: false, cornerRadius: 24)
    {
        _shelf = shelf;
        _shelf.ItemsChanged += () => Dispatcher.BeginInvoke(() =>
        {
            if (_shelf.Items.Count == 0)
            {
                _expanded = false;
                _selectMode = false;
                _selectedIds.Clear();
                _renamingId = null;
            }
            if (IsVisible) Rebuild();
        });

        Width = 216;
        Height = 228;
        SizeToContent = SizeToContent.Manual;
        AllowDrop = true;

        _shell.CornerRadius = new CornerRadius(24);
        _shell.BorderThickness = new Thickness(1);
        _shell.ClipToBounds = true;

        _rootLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rootLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _rootLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _headerHost.Padding = new Thickness(12, 8, 12, 0);
        Grid.SetRow(_headerHost, 0);
        _rootLayout.Children.Add(_headerHost);

        Grid.SetRow(_contentHost, 1);
        _rootLayout.Children.Add(_contentHost);

        _footerHost.Padding = new Thickness(12, 4, 12, 12);
        Grid.SetRow(_footerHost, 2);
        _rootLayout.Children.Add(_footerHost);

        _rootLayout.SizeChanged += (_, _) =>
        {
            if (_rootLayout.ActualWidth > 0 && _rootLayout.ActualHeight > 0)
            {
                _rootLayout.Clip = new RectangleGeometry(
                    new Rect(0, 0, _rootLayout.ActualWidth, _rootLayout.ActualHeight), 23, 23);
            }
        };

        _shell.Child = _rootLayout;
        Content = WrapWithGlassBackdrop(_shell);
        EnableUserResize(ModalResizeAxes.Both, minWidth: 200, minHeight: 208);

        DragEnter += (_, e) =>
        {
            _canAcceptCurrentDrag = !IsInternalDragOut && UniversalFileDropHelper.CanAcceptDrag(e.Data);
            if (_canAcceptCurrentDrag)
            {
                _isDragHovering = true;
                Rebuild();
            }
            e.Effects = _canAcceptCurrentDrag ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        DragLeave += (_, _) =>
        {
            _canAcceptCurrentDrag = false;
            if (_isDragHovering)
            {
                _isDragHovering = false;
                Rebuild();
            }
        };
        DragOver += (_, e) =>
        {
            bool ok = !IsInternalDragOut && (_canAcceptCurrentDrag || UniversalFileDropHelper.CanAcceptDrag(e.Data));
            _canAcceptCurrentDrag = ok;
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            _isDragHovering = false;
            _canAcceptCurrentDrag = false;
            if (!IsInternalDragOut)
            {
                AcceptExternalDrop(e.Data);
            }
            else
            {
                Rebuild();
            }
            e.Handled = true;
        };

        PreviewKeyDown += OnPreviewKeyDown;
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopMorph(applyFinal: false); };
        Closed += (_, _) => StopMorph(applyFinal: false);
        Rebuild();
    }

    protected override void OnUserResized()
    {
        StopMorph(applyFinal: false);
    }

    protected override bool HandleEscapeKey()
    {
        if (_activeMenu is { IsOpen: true })
        {
            _activeMenu.IsOpen = false;
            return true;
        }
        if (_renamingId is not null)
        {
            _pendingFocusItemId = _renamingId;
            _renamingId = null;
            Rebuild();
            return true;
        }
        if (_selectMode)
        {
            ExitSelectMode();
            return true;
        }
        if (_expanded)
        {
            _expanded = false;
            Rebuild();
            return true;
        }
        return false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

        if (ctrl && e.Key == Key.V && _renamingId is null && !KeyboardNavHelper.IsTextInputFocused())
        {
            HandleClipboardPaste();
            e.Handled = true;
            return;
        }

        if (_renamingId is not null || KeyboardNavHelper.IsTextInputFocused()) return;

        // Collapsed pod shortcuts when items are staged
        if (!_expanded && !_selectMode)
        {
            if (_shelf.Items.Count > 0 && ctrl && !shift && !alt && e.Key == Key.C)
            {
                var all = _shelf.Items.ToList();
                if (CopyFilesToClipboard(all))
                {
                    ShowToast("Copied", all.Count == 1 ? all[0].FileName : $"{all.Count} items");
                }
                e.Handled = true;
            }
            return;
        }

        // Select Mode shortcuts
        if (_selectMode)
        {
            if (ctrl && e.Key == Key.A)
            {
                if (_selectedIds.Count >= _itemCards.Count && _itemCards.Count > 0)
                {
                    _selectedIds.Clear();
                }
                else
                {
                    foreach (var entry in _itemCards) _selectedIds.Add(entry.Item.Id);
                }
                int idx = _itemCards.FindIndex(c => c.Card.IsKeyboardFocusWithin);
                if (idx >= 0) _pendingFocusItemId = _itemCards[idx].Item.Id;
                Rebuild();
                e.Handled = true;
                return;
            }
            if (ctrl && e.Key == Key.C && _selectedIds.Count > 0)
            {
                var picked = _shelf.Items.Where(i => _selectedIds.Contains(i.Id)).ToList();
                if (CopyFilesToClipboard(picked))
                {
                    ShowToast("Copied", picked.Count == 1 ? picked[0].FileName : $"{picked.Count} items");
                    ExitSelectMode();
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Delete && _selectedIds.Count > 0)
            {
                _shelf.RemoveMany(_selectedIds.ToList());
                ExitSelectMode();
                e.Handled = true;
                return;
            }
        }

        if (_itemCards.Count == 0) return;

        int cur = _itemCards.FindIndex(c => c.Card.IsKeyboardFocusWithin);
        bool onCardDirectly = cur >= 0 && ReferenceEquals(Keyboard.FocusedElement, _itemCards[cur].Card);

        if (e.Key == Key.Down)
        {
            int next = cur < 0 ? 0 : Math.Min(_itemCards.Count - 1, cur + 1);
            KeyboardNavHelper.FocusByKeyboard(_itemCards[next].Card);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Up && cur >= 0)
        {
            KeyboardNavHelper.FocusByKeyboard(_itemCards[Math.Max(0, cur - 1)].Card);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Home)
        {
            KeyboardNavHelper.FocusByKeyboard(_itemCards[0].Card);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.End)
        {
            KeyboardNavHelper.FocusByKeyboard(_itemCards[^1].Card);
            e.Handled = true;
            return;
        }

        if (cur < 0 || !onCardDirectly) return;
        var (_, item, moreBtn) = _itemCards[cur];

        if (_selectMode)
        {
            if (e.Key is Key.Space or Key.Enter)
            {
                if (!_selectedIds.Add(item.Id)) _selectedIds.Remove(item.Id);
                _pendingFocusItemId = item.Id;
                Rebuild();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Enter)
        {
            OpenItemDefault(item);
            e.Handled = true;
        }
        else if (ctrl && !shift && !alt && e.Key == Key.C)
        {
            if (CopyFilesToClipboard([item])) ShowToast("Copied", item.FileName);
            e.Handled = true;
        }
        else if (!ctrl && !shift && !alt && e.Key == Key.F2)
        {
            _renamingId = item.Id;
            Rebuild();
            e.Handled = true;
        }
        else if (!ctrl && !shift && !alt && e.Key == Key.Delete)
        {
            _pendingFocusItemId = cur + 1 < _itemCards.Count
                ? _itemCards[cur + 1].Item.Id
                : (cur > 0 ? _itemCards[cur - 1].Item.Id : null);
            _shelf.Remove(item.Id);
            e.Handled = true;
        }
        else if (!ctrl && !shift && !alt && e.Key == Key.P)
        {
            _pendingFocusItemId = item.Id;
            _shelf.TogglePin(item.Id);
            e.Handled = true;
        }
        else if ((e.Key == Key.Apps || (shift && e.Key == Key.F10)) && moreBtn is not null)
        {
            OpenItemMenu(moreBtn, item, EffectiveIsLight);
            e.Handled = true;
        }
    }

    public void AcceptExternalDrop(IDataObject data)
    {
        var payload = UniversalFileDropHelper.ExtractFromDragData(data, ResolveMaxVirtualBytes());
        if (payload.HasAny)
        {
            DroppedDuringAutoOpen = true;
            ApplyDropPayload(payload);
        }
        else
        {
            Rebuild();
        }
    }

    private long ResolveMaxVirtualBytes()
    {
        int mb = SettingsService.Current.Dropper.MaxFileSizeMb;
        return mb <= 0 ? 512L * 1024L * 1024L : mb * 1024L * 1024L;
    }

    private void ApplyDropPayload(ExtractedDropPayload payload)
    {
        if (payload.Paths.Count > 0)
        {
            HandleAddResult(_shelf.AddFiles(payload.Paths));
            return;
        }

        if (payload.VirtualFiles.Count > 0 || payload.SkippedVirtualTooLarge > 0)
        {
            HandleAddResult(_shelf.AddVirtualFiles(payload.VirtualFiles, payload.SkippedVirtualTooLarge));
            return;
        }

        if (payload.PngBytes is { Length: > 0 })
        {
            var added = _shelf.AddPngBytes(payload.PngBytes);
            if (added is not null)
            {
                ShowToast("Added to Dropper", added.FileName);
            }
            else
            {
                int limitMb = SettingsService.Current.Dropper.MaxFileSizeMb;
                bool overSize = limitMb > 0 && payload.PngBytes.LongLength > limitMb * 1024L * 1024L;
                ShowToast(
                    overSize ? "File too large" : "Dropper full",
                    overSize ? $"Max size is {limitMb} MB" : $"Limit is {SettingsService.Current.Dropper.MaxHeldFiles} files");
            }
            Rebuild();
            return;
        }

        if (payload.Image is not null)
        {
            var added = _shelf.AddBitmapImage(payload.Image);
            if (added is not null)
            {
                ShowToast("Added to Dropper", added.FileName);
            }
            else
            {
                ShowToast("Dropper full", $"Limit is {SettingsService.Current.Dropper.MaxHeldFiles} files");
            }
            Rebuild();
            return;
        }

        Rebuild();
    }

    private void HandleClipboardPaste()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            var payload = UniversalFileDropHelper.ExtractFromClipboard(hwnd, ResolveMaxVirtualBytes());
            if (payload.HasAny)
            {
                ApplyDropPayload(payload);
            }
        }
        catch { }
    }

    private void HandleAddResult(DropperAddResult res)
    {
        string maxLabel = SettingsService.Current.Dropper.MaxFileSizeMb <= 0
            ? "512 MB"
            : $"{SettingsService.Current.Dropper.MaxFileSizeMb} MB";

        if (res.Added > 0)
        {
            string body = res.Added == 1 ? "1 item ready" : $"{res.Added} items ready";
            if (res.SkippedTooLarge > 0) body += $" \u00B7 {res.SkippedTooLarge} over {maxLabel}";
            else if (res.SkippedFull > 0) body += $" \u00B7 {res.SkippedFull} skipped (full)";
            ShowToast("Added to Dropper", body);
        }
        else if (res.SkippedTooLarge > 0)
        {
            ShowToast("File too large", $"Max size is {maxLabel}");
        }
        else if (res.SkippedFull > 0)
        {
            ShowToast("Dropper full", $"Limit is {SettingsService.Current.Dropper.MaxHeldFiles} files");
        }
        Rebuild();
    }

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        Rebuild();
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
        var items = _shelf.Items;

        if (items.Count == 0)
        {
            _expanded = false;
            _selectMode = false;
            _selectedIds.Clear();
            _renamingId = null;
        }
        else
        {
            _selectedIds.RemoveWhere(id => items.All(i => i.Id != id));
            if (_selectMode && _selectedIds.Count == 0 && items.Count > 0)
            {
                // Keep select mode open even at 0 selected so user can pick freely
            }
        }

        int prevMode = _lastLayoutMode;
        int nextMode = (items.Count == 0 || (!_expanded && !_selectMode)) ? 0 : (_selectMode ? 2 : 1);
        UpdateWindowDimensions(items.Count);

        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = _isDragHovering
            ? new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA))
            : ModalChromeBuilder.GlassRimBrush(isLight);

        _footerHost.Child = null;
        _footerHost.Visibility = Visibility.Collapsed;
        _itemCards.Clear();
        _listScroll = null;

        if (items.Count == 0)
        {
            BuildEmptyPod(isLight);
        }
        else if (_selectMode)
        {
            BuildSelectModePod(items, isLight);
        }
        else if (_expanded)
        {
            BuildExpandedListPod(items, isLight);
        }
        else if (items.Count == 1)
        {
            BuildSingleItemPod(items[0], isLight);
        }
        else
        {
            BuildMultiStackPod(items, isLight);
        }

        if (IsVisible && prevMode >= 0 && prevMode != nextMode)
        {
            PlayModeTransition(prevMode, nextMode);
        }
    }

    private void UpdateWindowDimensions(int itemCount)
    {
        int mode = (itemCount == 0 || (!_expanded && !_selectMode)) ? 0 : (_selectMode ? 2 : 1);
        double targetW;
        double targetH;

        if (mode == 0)
        {
            targetW = 216;
            targetH = 228;
        }
        else if (mode == 2)
        {
            targetW = 280;
            targetH = Math.Clamp(62 + (itemCount * 54) + 52, 240, 380);
        }
        else
        {
            targetW = 280;
            targetH = Math.Clamp(62 + (itemCount * 54) + 14, 216, 344);
        }

        if (HasUserResized)
        {
            // Keep user's custom size while staying inside the same mode; only widen smoothly if entering expanded list from narrow pod
            if (mode != 0 && _lastLayoutMode == 0 && Width < 252)
            {
                AnimateWindowBounds(280, Height);
            }
            _lastLayoutMode = mode;
            return;
        }

        _lastLayoutMode = mode;
        AnimateWindowBounds(targetW, targetH);
    }

    private void AnimateWindowBounds(double targetW, double targetH)
    {
        if (!IsVisible)
        {
            StopMorph(applyFinal: false);
            Width = targetW;
            Height = targetH;
            return;
        }

        double curW = !double.IsNaN(Width) && Width > 1 ? Width : ActualWidth;
        double curH = !double.IsNaN(Height) && Height > 1 ? Height : ActualHeight;

        // If already morphing to this exact size, let the active morph finish untouched
        if (_morphActive &&
            Math.Abs(_morphTargetW - targetW) < 0.5 &&
            Math.Abs(_morphTargetH - targetH) < 0.5)
        {
            return;
        }

        if (Math.Abs(curW - targetW) < 0.5 && Math.Abs(curH - targetH) < 0.5)
        {
            return;
        }

        // Keep horizontal center anchored smoothly while clamping cleanly inside screen WorkArea
        double baseW = _morphActive ? _morphTargetW : curW;
        double baseLeft = _morphActive ? _morphTargetLeft : Left;
        double centerX = baseLeft + (baseW / 2.0);
        var wa = SystemParameters.WorkArea;
        double targetLeft = Math.Clamp(centerX - (targetW / 2.0), wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - targetW - 8));

        _morphStartW = curW;
        _morphStartH = curH;
        _morphStartLeft = Left;
        _morphTargetW = targetW;
        _morphTargetH = targetH;
        _morphTargetLeft = targetLeft;
        _morphStartTimestamp = Stopwatch.GetTimestamp();

        if (!_morphActive)
        {
            _morphActive = true;
            GlassBackdrop.BeginMorph();
            _morphRenderHandler = (_, _) => StepMorph();
            CompositionTarget.Rendering += _morphRenderHandler;
        }
    }

    private void StepMorph()
    {
        if (!_morphActive || !IsVisible)
        {
            StopMorph(applyFinal: false);
            return;
        }

        double elapsed = (Stopwatch.GetTimestamp() - _morphStartTimestamp) / (double)Stopwatch.Frequency;
        double t = Math.Clamp(elapsed / MorphDurationSec, 0.0, 1.0);
        // Smooth Quartic Ease-Out (Apple-style fast launch, silky settle, independent of Windows animation settings)
        double inv = 1.0 - t;
        double eased = 1.0 - (inv * inv * inv * inv);

        double w = _morphStartW + ((_morphTargetW - _morphStartW) * eased);
        double h = _morphStartH + ((_morphTargetH - _morphStartH) * eased);
        double l = _morphStartLeft + ((_morphTargetLeft - _morphStartLeft) * eased);

        Left = l;
        Width = w;
        Height = h;

        if (t >= 1.0)
        {
            StopMorph(applyFinal: true);
        }
        else
        {
            GlassBackdrop.CaptureMorphFrame(l, Top, w, h);
        }
    }

    private void StopMorph(bool applyFinal)
    {
        if (!_morphActive) return;
        _morphActive = false;
        if (_morphRenderHandler is not null)
        {
            CompositionTarget.Rendering -= _morphRenderHandler;
            _morphRenderHandler = null;
        }
        if (applyFinal)
        {
            Left = _morphTargetLeft;
            Width = _morphTargetW;
            Height = _morphTargetH;
        }
        GlassBackdrop.EndMorph();
    }

    private void PlayModeTransition(int prevMode, int nextMode)
    {
        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var contentDur = TimeSpan.FromMilliseconds(210);
        var chromeDur = TimeSpan.FromMilliseconds(160);

        if (prevMode == 0 && nextMode > 0)
        {
            // Expanding Pod -> List: gentle upward glide + micro-scale settle + fade-in
            var scale = new ScaleTransform(0.965, 0.965);
            var slide = new TranslateTransform(0, 10);
            _contentHost.RenderTransformOrigin = new Point(0.5, 0.5);
            _contentHost.RenderTransform = new TransformGroup { Children = [scale, slide] };
            _contentHost.Opacity = 0.0;

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.965, 1.0, contentDur) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.965, 1.0, contentDur) { EasingFunction = ease });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, contentDur) { EasingFunction = ease });
            _contentHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, contentDur) { EasingFunction = ease });

            _headerHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1.0, chromeDur) { EasingFunction = ease });
        }
        else if (prevMode > 0 && nextMode == 0)
        {
            // Collapsing List -> Pod: folds gently into the fanned stack
            var scale = new ScaleTransform(1.045, 1.045);
            var slide = new TranslateTransform(0, -6);
            _contentHost.RenderTransformOrigin = new Point(0.5, 0.5);
            _contentHost.RenderTransform = new TransformGroup { Children = [scale, slide] };
            _contentHost.Opacity = 0.0;

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.045, 1.0, contentDur) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.045, 1.0, contentDur) { EasingFunction = ease });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, contentDur) { EasingFunction = ease });
            _contentHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, contentDur) { EasingFunction = ease });

            _headerHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1.0, chromeDur) { EasingFunction = ease });
            if (_footerHost.Visibility == Visibility.Visible)
            {
                var footSlide = new TranslateTransform(0, 6);
                _footerHost.RenderTransform = footSlide;
                footSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, chromeDur) { EasingFunction = ease });
                _footerHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, chromeDur) { EasingFunction = ease });
            }
        }
        else
        {
            // Expanded List <-> Select Mode
            _headerHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.45, 1.0, chromeDur) { EasingFunction = ease });
            if (nextMode == 2 && _footerHost.Visibility == Visibility.Visible)
            {
                var footSlide = new TranslateTransform(0, 10);
                _footerHost.RenderTransform = footSlide;
                footSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, contentDur) { EasingFunction = ease });
                _footerHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, contentDur) { EasingFunction = ease });
            }
        }
    }

    private void BuildEmptyPod(bool isLight)
    {
        _headerHost.Child = ModalChromeBuilder.BuildHeader(
            "Dropper", HandleBackClick, HandleCloseClick, BeginWindowDrag,
            isLight, showGrabber: true, titleFontSize: 12.5);

        var ringHost = new Grid { Margin = new Thickness(18, 2, 18, 8) };

        var dashedRect = new Rectangle
        {
            RadiusX = 16,
            RadiusY = 16,
            Stroke = _isDragHovering
                ? new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA))
                : new SolidColorBrush(isLight ? Color.FromArgb(0x36, 0x11, 0x11, 0x16) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 1.2,
            StrokeDashArray = [4, 4],
            Fill = _isDragHovering
                ? ModalChromeBuilder.SelectedRowSurface(isLight)
                : new SolidColorBrush(isLight ? Color.FromArgb(0x08, 0x11, 0x11, 0x16) : Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF))
        };
        ringHost.Children.Add(dashedRect);

        var dropStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var icon = LucideIcons.Create(LucideIcons.Download, 24, ModalChromeBuilder.TextSecondary(isLight), 1.7);
        icon.Margin = new Thickness(0, 0, 0, 8);
        dropStack.Children.Add(icon);
        dropStack.Children.Add(new TextBlock
        {
            Text = "Drop files",
            Foreground = ModalChromeBuilder.TextSecondary(isLight),
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        ringHost.Children.Add(dropStack);

        _contentHost.Content = ringHost;

        // Primary white pill: Add files
        var addBtn = ModalChromeBuilder.CreatePillButton("Add files", isPrimary: true, OpenFilePicker, isLight, height: 30);
        addBtn.MinWidth = 100;
        addBtn.HorizontalAlignment = HorizontalAlignment.Center;
        _footerHost.Child = addBtn;
        _footerHost.Visibility = Visibility.Visible;
    }

    private void BuildSingleItemPod(StagedFileItem item, bool isLight)
    {
        _headerHost.Child = ModalChromeBuilder.BuildHeader(
            "Dropper", HandleBackClick, HandleCloseClick, BeginWindowDrag,
            isLight, showGrabber: true, titleFontSize: 12.5);

        var heroCard = BuildHeroPreviewCard(item, 82, 102, isLight);
        heroCard.HorizontalAlignment = HorizontalAlignment.Center;
        heroCard.VerticalAlignment = VerticalAlignment.Center;
        heroCard.Cursor = Cursors.Hand;
        AttachDragAndDoubleClick(heroCard, () => [item], item);
        KeyboardNavHelper.MakeInteractive(heroCard, () => OpenItemDefault(item), isLight, accessibleName: item.FileName, cornerRadius: 12);

        _contentHost.Content = heroCard;

        // Bottom pill: filename >
        var pill = CreatePodExpandPill(item.FileName, isLight);
        _footerHost.Child = pill;
        _footerHost.Visibility = Visibility.Visible;
    }

    private void BuildMultiStackPod(IReadOnlyList<StagedFileItem> items, bool isLight)
    {
        _headerHost.Child = ModalChromeBuilder.BuildHeader(
            "Dropper", HandleBackClick, HandleCloseClick, BeginWindowDrag,
            isLight, showGrabber: true, titleFontSize: 12.5);

        var stage = new Grid
        {
            Width = 114,
            Height = 112,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand
        };

        // Back-most fanned card (-8 deg)
        if (items.Count >= 3)
        {
            var back2 = BuildHeroPreviewCard(items[2], 76, 96, isLight);
            back2.Opacity = 0.78;
            back2.RenderTransformOrigin = new Point(0.5, 0.5);
            back2.RenderTransform = new TransformGroup
            {
                Children = [new RotateTransform(-9), new TranslateTransform(-6, 4)]
            };
            stage.Children.Add(back2);
        }

        // Second fanned card (+7 deg)
        var back1 = BuildHeroPreviewCard(items[1], 76, 96, isLight);
        back1.Opacity = 0.88;
        back1.RenderTransformOrigin = new Point(0.5, 0.5);
        back1.RenderTransform = new TransformGroup
        {
            Children = [new RotateTransform(7.5), new TranslateTransform(6, 2)]
        };
        stage.Children.Add(back1);

        // Front hero card
        var front = BuildHeroPreviewCard(items[0], 78, 98, isLight);
        stage.Children.Add(front);

        // White count badge
        var badge = new Border
        {
            MinWidth = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(5, 0, 5, 0),
            Background = ModalChromeBuilder.AccentFill(isLight),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 8, 0),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = items.Count.ToString(),
                Foreground = ModalChromeBuilder.AccentText(isLight),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        stage.Children.Add(badge);

        // Drag stack drags ALL items out at once
        AttachDragAndDoubleClick(stage, () => _shelf.Items.ToList(), openOnDoubleClick: null, onClickExpand: () =>
        {
            _expanded = true;
            Rebuild();
        });
        KeyboardNavHelper.MakeInteractive(stage, () =>
        {
            _expanded = true;
            Rebuild();
        }, isLight, accessibleName: $"{items.Count} staged items", cornerRadius: 14);

        _contentHost.Content = stage;

        var pill = CreatePodExpandPill($"{items.Count} items", isLight);
        _footerHost.Child = pill;
        _footerHost.Visibility = Visibility.Visible;
    }

    private void BuildExpandedListPod(IReadOnlyList<StagedFileItem> items, bool isLight)
    {
        var rightBar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        if (items.Count >= 2)
        {
            var zipAllBtn = ModalChromeBuilder.CreatePillButton("Zip all", false, () =>
            {
                var zip = _shelf.CompressItemsToZip(items.Select(i => i.Id));
                if (zip is not null) ShowToast("Compressed", zip.FileName);
            }, isLight, height: 24);
            zipAllBtn.Padding = new Thickness(9, 0, 9, 0);
            zipAllBtn.Margin = new Thickness(0, 0, 6, 0);
            rightBar.Children.Add(zipAllBtn);
        }

        var clearBtn = ModalChromeBuilder.CreatePillButton("Clear", false, () => _shelf.Clear(), isLight, height: 24);
        clearBtn.Padding = new Thickness(9, 0, 9, 0);
        clearBtn.Margin = new Thickness(0, 0, 6, 0);
        rightBar.Children.Add(clearBtn);

        string title = items.Count == 1 ? "1 item" : $"{items.Count} items";
        _headerHost.Child = ModalChromeBuilder.BuildHeader(
            title,
            onBack: () => { _expanded = false; _renamingId = null; Rebuild(); },
            onClose: HandleCloseClick,
            onDrag: BeginWindowDrag,
            isLight: isLight,
            showGrabber: true,
            rightExtras: rightBar,
            titleFontSize: 12);

        _contentHost.Content = BuildScrollableItemList(items, isLight, selectMode: false);
    }

    private void BuildSelectModePod(IReadOnlyList<StagedFileItem> items, bool isLight)
    {
        var doneBtn = ModalChromeBuilder.CreatePillButton("Done", isPrimary: true, ExitSelectMode, isLight, height: 26);
        doneBtn.Padding = new Thickness(12, 0, 12, 0);
        doneBtn.Margin = new Thickness(0, 0, 6, 0);

        _headerHost.Child = ModalChromeBuilder.BuildHeader(
            $"{_selectedIds.Count} selected",
            onBack: ExitSelectMode,
            onClose: HandleCloseClick,
            onDrag: BeginWindowDrag,
            isLight: isLight,
            showGrabber: true,
            rightExtras: doneBtn,
            showBack: false,
            titleFontSize: 12.5);

        _contentHost.Content = BuildScrollableItemList(items, isLight, selectMode: true);

        // Bottom 3 floating glass pills: Copy | Zip | Remove
        var actionGrid = new Grid();
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        bool hasSelection = _selectedIds.Count > 0;

        var copyPill = ModalChromeBuilder.CreatePillButton("Copy", false, () =>
        {
            if (!hasSelection) return;
            var picked = _shelf.Items.Where(i => _selectedIds.Contains(i.Id)).ToList();
            if (CopyFilesToClipboard(picked))
            {
                ShowToast("Copied", picked.Count == 1 ? picked[0].FileName : $"{picked.Count} items");
                ExitSelectMode();
            }
        }, isLight, height: 28);
        copyPill.Opacity = hasSelection ? 1.0 : 0.45;
        Grid.SetColumn(copyPill, 0);
        actionGrid.Children.Add(copyPill);

        var zipPill = ModalChromeBuilder.CreatePillButton("Zip", false, () =>
        {
            if (!hasSelection) return;
            var zip = _shelf.CompressItemsToZip(_selectedIds.ToList());
            if (zip is not null) ShowToast("Compressed", zip.FileName);
            ExitSelectMode();
        }, isLight, height: 28);
        zipPill.Opacity = hasSelection ? 1.0 : 0.45;
        Grid.SetColumn(zipPill, 2);
        actionGrid.Children.Add(zipPill);

        var removePill = ModalChromeBuilder.CreatePillButton("Remove", false, () =>
        {
            if (!hasSelection) return;
            _shelf.RemoveMany(_selectedIds.ToList());
            ExitSelectMode();
        }, isLight, isDestructive: true, height: 28);
        removePill.Opacity = hasSelection ? 1.0 : 0.45;
        Grid.SetColumn(removePill, 4);
        actionGrid.Children.Add(removePill);

        _footerHost.Child = actionGrid;
        _footerHost.Visibility = Visibility.Visible;
    }

    private ScrollViewer BuildScrollableItemList(IReadOnlyList<StagedFileItem> items, bool isLight, bool selectMode)
    {
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            FocusVisualStyle = null
        };
        _listScroll = scroll;

        var list = new StackPanel { Margin = new Thickness(12, 2, 12, 12) };
        var idleBg = ModalChromeBuilder.SurfaceRow(isLight);
        var hoverBg = ModalChromeBuilder.SurfaceHover(isLight);
        var selBg = ModalChromeBuilder.SelectedRowSurface(isLight);
        var selBorder = ModalChromeBuilder.SelectedRowBorder(isLight);
        var normalBorder = ModalChromeBuilder.GlassCardRim(isLight);

        foreach (var item in items)
        {
            bool isSelected = selectMode && _selectedIds.Contains(item.Id);

            var card = new Border
            {
                Height = 46,
                CornerRadius = new CornerRadius(11),
                Background = isSelected ? selBg : idleBg,
                BorderBrush = isSelected ? selBorder : normalBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Thumbnail or Windows Shell icon (30x30)
            var thumb = BuildSmallThumb(item, 30, isLight);
            thumb.Margin = new Thickness(0, 0, 9, 0);
            Grid.SetColumn(thumb, 0);
            row.Children.Add(thumb);

            // Title + meta (or inline rename TextBox)
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            var captured = item;

            if (!selectMode && _renamingId == item.Id)
            {
                var renameBox = new TextBox
                {
                    Text = item.FileName,
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = ModalChromeBuilder.TextPrimary(isLight),
                    CaretBrush = ModalChromeBuilder.TextPrimary(isLight),
                    Background = ModalChromeBuilder.SurfaceHover(isLight),
                    BorderBrush = ModalChromeBuilder.SelectedRowBorder(isLight),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(4, 1, 4, 1)
                };
                renameBox.Loaded += (_, _) =>
                {
                    renameBox.Focus();
                    int dot = item.IsDirectory ? -1 : item.FileName.LastIndexOf('.');
                    renameBox.Select(0, dot > 0 ? dot : item.FileName.Length);
                };
                void CommitRename()
                {
                    if (_renamingId != captured.Id) return;
                    _renamingId = null;
                    _pendingFocusItemId = captured.Id;
                    if (_shelf.Rename(captured.Id, renameBox.Text))
                    {
                        ShowToast("Renamed", renameBox.Text.Trim());
                    }
                    else
                    {
                        Rebuild();
                    }
                }
                renameBox.KeyDown += (_, ke) =>
                {
                    if (ke.Key == Key.Enter) { ke.Handled = true; CommitRename(); }
                    else if (ke.Key == Key.Escape) { ke.Handled = true; _renamingId = null; Rebuild(); }
                };
                renameBox.LostFocus += (_, _) => CommitRename();
                renameBox.MouseLeftButtonDown += (_, me) => me.Handled = true;
                info.Children.Add(renameBox);
            }
            else
            {
                info.Children.Add(new TextBlock
                {
                    Text = item.FileName,
                    Foreground = ModalChromeBuilder.TextPrimary(isLight),
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            string meta = item.IsPinned ? $"Pinned \u00B7 {item.SizeLabel}" : item.SizeLabel;
            info.Children.Add(new TextBlock
            {
                Text = meta,
                Foreground = ModalChromeBuilder.TextMuted(isLight),
                FontSize = 9.5,
                Margin = new Thickness(0, 1, 0, 0)
            });

            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            // Right control: check circle in Select Mode, 3-dot button in normal Expanded List
            Border? moreBtn = null;
            if (selectMode)
            {
                var check = ModalChromeBuilder.CreateCheckCircle(isSelected, isLight, 20);
                Grid.SetColumn(check, 2);
                row.Children.Add(check);
            }
            else
            {
                moreBtn = ModalChromeBuilder.CreateMoreDotsButton(trigger => OpenItemMenu(trigger, captured, isLight), isLight, 22);
                Grid.SetColumn(moreBtn, 2);
                row.Children.Add(moreBtn);
            }

            card.Child = row;
            card.MouseEnter += (_, _) => { if (!isSelected) card.Background = hoverBg; };
            card.MouseLeave += (_, _) => { if (!isSelected) card.Background = idleBg; };

            if (selectMode)
            {
                // Dragging any selected row drags ALL selected items; clicking toggles check!
                AttachSelectableRowBehavior(card, captured);
            }
            else if (_renamingId != item.Id)
            {
                AttachExpandedRowBehavior(card, captured);
            }

            if (_renamingId != item.Id)
            {
                KeyboardNavHelper.AttachFocusRing(card, isLight, cornerRadius: 11, outset: 1.2, accessibleName: captured.FileName);
                card.GotKeyboardFocus += (_, _) =>
                {
                    if (KeyboardNavHelper.IsKeyboardMode && _listScroll is not null)
                    {
                        SmoothScrollHelper.EnsureVisible(_listScroll, card, 10, 12);
                    }
                };
            }

            _itemCards.Add((card, captured, moreBtn));
            list.Children.Add(card);
        }

        scroll.Content = list;

        if (_pendingFocusItemId is string focusId)
        {
            _pendingFocusItemId = null;
            var match = _itemCards.FirstOrDefault(c => c.Item.Id == focusId).Card;
            if (match is not null && KeyboardNavHelper.IsKeyboardMode)
            {
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => KeyboardNavHelper.FocusByKeyboard(match));
            }
        }

        return scroll;
    }

    private void OpenItemMenu(Border trigger, StagedFileItem item, bool isLight)
    {
        bool isImg = !item.IsDirectory && ShellIconHelper.IsImageFile(item.StagedPath);
        var actions = new List<GlassMenuItem>
        {
            new("Open", LucideIcons.Eye, () => OpenItemDefault(item)),
            new("Copy", LucideIcons.Copy, () =>
            {
                if (CopyFilesToClipboard([item])) ShowToast("Copied", item.FileName);
            })
        };

        if (isImg)
        {
            actions.Add(new("Copy image", LucideIcons.ImageIcon, () =>
            {
                var bmp = ShellIconHelper.TryLoadFullImage(item.StagedPath);
                if (bmp is not null)
                {
                    try
                    {
                        System.Windows.Clipboard.SetImage(bmp);
                        ShowToast("Image copied", item.FileName);
                    }
                    catch { }
                }
            }));
        }

        actions.Add(new("Copy path", LucideIcons.Link2, () =>
        {
            try
            {
                System.Windows.Clipboard.SetText(item.StagedPath);
                ShowToast("Path copied", item.FileName);
            }
            catch { }
        }));

        actions.Add(new("Rename", LucideIcons.Pencil, () =>
        {
            _renamingId = item.Id;
            Rebuild();
        }));

        actions.Add(new("Compress", LucideIcons.Archive, () =>
        {
            var zip = _shelf.CompressItemsToZip([item.Id]);
            if (zip is not null) ShowToast("Compressed", zip.FileName);
        }));

        actions.Add(new("Show in Explorer", LucideIcons.Folder, () =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.StagedPath}\"") { UseShellExecute = true });
            }
            catch { }
        }));

        actions.Add(new(item.IsPinned ? "Unpin" : "Pin", LucideIcons.Pin, () =>
        {
            _shelf.TogglePin(item.Id);
        }));

        actions.Add(new("Select", LucideIcons.CheckCircle, () =>
        {
            _selectMode = true;
            _selectedIds.Clear();
            _selectedIds.Add(item.Id);
            Rebuild();
        }));

        actions.Add(new("Remove", LucideIcons.Trash2, () => _shelf.Remove(item.Id), IsDestructive: true, SeparatorBefore: true));

        _activeMenu = ModalChromeBuilder.ShowGlassContextMenu(trigger, actions, isLight);
    }

    private Border CreatePodExpandPill(string label, bool isLight)
    {
        var idle = ModalChromeBuilder.SurfaceRow(isLight);
        var hover = ModalChromeBuilder.SurfaceHover(isLight);

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            MaxWidth = 132,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        var chev = LucideIcons.Create(LucideIcons.ChevronRight, 12, ModalChromeBuilder.TextSecondary(isLight), 2.1);
        chev.Margin = new Thickness(5, 0, 0, 0);
        content.Children.Add(chev);

        var pill = new Border
        {
            Height = 30,
            MaxWidth = 176,
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(12, 0, 10, 0),
            Background = idle,
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = content
        };
        pill.MouseEnter += (_, _) => pill.Background = hover;
        pill.MouseLeave += (_, _) => pill.Background = idle;
        pill.MouseLeftButtonDown += (_, e) => e.Handled = true;
        pill.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _expanded = true;
            Rebuild();
        };
        KeyboardNavHelper.MakeInteractive(pill, () =>
        {
            _expanded = true;
            Rebuild();
        }, isLight, accessibleName: $"Expand {label}", cornerRadius: 15);
        return pill;
    }

    private static Border BuildHeroPreviewCard(StagedFileItem item, double w, double h, bool isLight)
    {
        var card = new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(12),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight),
            BorderThickness = new Thickness(1),
            ClipToBounds = true
        };

        var thumb = !item.IsDirectory ? ShellIconHelper.TryLoadImageThumbnail(item.StagedPath, 200) : null;
        if (thumb is not null)
        {
            card.Clip = new RectangleGeometry(new Rect(0, 0, w, h), 12, 12);
            card.Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill };
            return card;
        }

        var shellIcon = ShellIconHelper.GetShellIcon(item.StagedPath, item.IsDirectory);
        if (shellIcon is not null)
        {
            card.Child = new Image
            {
                Source = shellIcon,
                Width = 44,
                Height = 44,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            return card;
        }

        card.Child = LucideIcons.Create(
            item.IsDirectory ? LucideIcons.Folder : LucideIcons.FileIcon,
            30,
            ModalChromeBuilder.TextSecondary(isLight),
            1.7);
        return card;
    }

    private static Border BuildSmallThumb(StagedFileItem item, double size, bool isLight)
    {
        var box = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(7),
            Background = ModalChromeBuilder.SurfaceHover(isLight),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center
        };

        var thumb = !item.IsDirectory ? ShellIconHelper.TryLoadImageThumbnail(item.StagedPath, 96) : null;
        if (thumb is not null)
        {
            box.Clip = new RectangleGeometry(new Rect(0, 0, size, size), 7, 7);
            box.Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill };
            return box;
        }

        var shellIcon = ShellIconHelper.GetShellIcon(item.StagedPath, item.IsDirectory);
        if (shellIcon is not null)
        {
            box.Background = Brushes.Transparent;
            box.Child = new Image { Source = shellIcon, Width = size - 2, Height = size - 2, Stretch = Stretch.Uniform };
            return box;
        }

        box.Child = LucideIcons.Create(
            item.IsDirectory ? LucideIcons.Folder : LucideIcons.FileIcon,
            16,
            ModalChromeBuilder.TextSecondary(isLight),
            1.8);
        return box;
    }

    private void AttachDragAndDoubleClick(
        UIElement target, Func<List<StagedFileItem>> getItems,
        StagedFileItem? openOnDoubleClick, Action? onClickExpand = null)
    {
        target.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2 && openOnDoubleClick is not null)
            {
                OpenItemDefault(openOnDoubleClick);
                e.Handled = true;
                return;
            }
            _dragStart = e.GetPosition(target);
            _isDragPrimed = true;
            e.Handled = true;
        };
        target.MouseMove += (_, e) =>
        {
            if (!_isDragPrimed || e.LeftButton != MouseButtonState.Pressed) return;
            if ((e.GetPosition(target) - _dragStart).Length > 6)
            {
                _isDragPrimed = false;
                BeginDragOut(target, getItems());
            }
        };
        target.MouseLeftButtonUp += (_, e) =>
        {
            if (_isDragPrimed && onClickExpand is not null)
            {
                _isDragPrimed = false;
                onClickExpand();
                e.Handled = true;
            }
            else
            {
                _isDragPrimed = false;
            }
        };
    }

    private void AttachExpandedRowBehavior(Border card, StagedFileItem item)
    {
        card.MouseLeftButtonDown += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                _selectMode = true;
                _selectedIds.Clear();
                _selectedIds.Add(item.Id);
                Rebuild();
                e.Handled = true;
                return;
            }
            if (e.ClickCount == 2)
            {
                OpenItemDefault(item);
                e.Handled = true;
                return;
            }
            _dragStart = e.GetPosition(card);
            _isDragPrimed = true;
            e.Handled = true;
        };
        card.MouseMove += (_, e) =>
        {
            if (!_isDragPrimed || e.LeftButton != MouseButtonState.Pressed) return;
            if ((e.GetPosition(card) - _dragStart).Length > 6)
            {
                _isDragPrimed = false;
                BeginDragOut(card, [item]);
            }
        };
        card.MouseLeftButtonUp += (_, _) => _isDragPrimed = false;
    }

    private void AttachSelectableRowBehavior(Border card, StagedFileItem item)
    {
        card.MouseLeftButtonDown += (_, e) =>
        {
            _dragStart = e.GetPosition(card);
            _isDragPrimed = true;
            e.Handled = true;
        };
        card.MouseMove += (_, e) =>
        {
            if (!_isDragPrimed || e.LeftButton != MouseButtonState.Pressed) return;
            if ((e.GetPosition(card) - _dragStart).Length > 8)
            {
                _isDragPrimed = false;
                var dragList = _selectedIds.Contains(item.Id)
                    ? _shelf.Items.Where(i => _selectedIds.Contains(i.Id)).ToList()
                    : [item];
                BeginDragOut(card, dragList);
            }
        };
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (_isDragPrimed)
            {
                _isDragPrimed = false;
                if (!_selectedIds.Add(item.Id)) _selectedIds.Remove(item.Id);
                Rebuild();
                e.Handled = true;
            }
        };
    }

    private static void BeginDragOut(DependencyObject source, List<StagedFileItem> items)
    {
        var paths = items
            .Where(i => i.IsDirectory ? Directory.Exists(i.StagedPath) : File.Exists(i.StagedPath))
            .Select(i => i.StagedPath)
            .ToArray();

        if (paths.Length == 0) return;

        IsInternalDragOut = true;
        try
        {
            var data = UniversalFileDropHelper.CreateUniversalFileDataObject(paths);
            DragDrop.DoDragDrop(source, data, DragDropEffects.Copy);
        }
        finally
        {
            IsInternalDragOut = false;
        }
    }

    private static bool CopyFilesToClipboard(List<StagedFileItem> items)
    {
        var paths = items
            .Where(i => i.IsDirectory ? Directory.Exists(i.StagedPath) : File.Exists(i.StagedPath))
            .Select(i => i.StagedPath)
            .ToArray();
        if (paths.Length == 0) return false;
        try
        {
            var data = UniversalFileDropHelper.CreateUniversalFileDataObject(paths);
            System.Windows.Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void OpenItemDefault(StagedFileItem item)
    {
        ShellIconHelper.OpenPathWithFallback(item.StagedPath);
    }

    private void OpenFilePicker()
    {
        var dlg = new OpenFileDialog { Multiselect = true };
        if (dlg.ShowDialog() == true)
        {
            HandleAddResult(_shelf.AddFiles(dlg.FileNames));
        }
    }

    private void ShowToast(string title, string? body = null)
    {
        GlassToastWindow.ShowIfEnabled(
            SettingsService.Current,
            SettingsService.Current.Dropper.Notification,
            title,
            body);
    }
}
