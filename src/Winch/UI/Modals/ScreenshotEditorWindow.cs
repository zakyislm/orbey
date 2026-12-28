using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using Winch.Core.Settings;
using Winch.Core.Win32;
using Winch.Features.Screenshot;
using Winch.UI.Theme;

namespace Winch.UI.Modals;

public enum MarkupTool { SelectText, Pen, Highlighter, Box, Arrow, Text }

/// <summary>
/// Post-capture Fast Markup editor modal: Pen, Highlighter, Box, Arrow, Text, Undo, Copy, Save.
/// </summary>
public sealed class ScreenshotEditorWindow : Window
{
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0xFF, 0x3B, 0x30), // Red
        Color.FromRgb(0xFF, 0xD6, 0x0A), // Yellow
        Color.FromRgb(0x34, 0xC7, 0x59), // Green
        Color.FromRgb(0x0A, 0x84, 0xFF), // Blue
        Color.FromRgb(0xFF, 0xFF, 0xFF), // White
        Color.FromRgb(0x11, 0x11, 0x16)  // Black
    ];

    private readonly AppSettings _settings;
    private readonly BitmapSource _sourceImage;
    private readonly Action _onDone;

    private readonly Grid _canvasHost = new();
    private readonly Canvas _drawCanvas = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Canvas _selectionOverlay = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly StackPanel _toolPanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _colorPanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<UIElement> _undoStack = [];
    private List<OcrWordBox> _ocrWordsDip = [];

    private MarkupTool _activeTool = MarkupTool.SelectText;
    private Color _activeColor = Palette[0];
    private bool _isDrawing;
    private Point _startPt;
    private UIElement? _activeShape;
    private Polyline? _activePolyline;
    private Canvas? _activeHighlightGroup;
    private TextBox? _activeTextBox;
    private System.Windows.Controls.Primitives.Popup? _saveMenuPopup;
    private readonly Dictionary<string, FrameworkElement> _toolbarControls = new();
    private string? _pendingFocusKey;
    private int _selAnchorIdx = -1;
    private string _selectedText = string.Empty;

    public ScreenshotEditorWindow(AppSettings settings, BitmapSource sourceImage, Action onDone, bool showDimensions = true)
    {
        _settings = settings;
        _sourceImage = sourceImage;
        _onDone = onDone;

        LiquidGlassHelper.AttachGlassChrome(this);
        KeyboardNavHelper.AttachWindow(this);
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;

        var area = SystemParameters.WorkArea;
        double maxCanvasW = Math.Min(860, area.Width - 120);
        double maxCanvasH = Math.Min(540, area.Height - 180);
        double scale = Math.Min(1.0, Math.Min(maxCanvasW / Math.Max(1, sourceImage.PixelWidth), maxCanvasH / Math.Max(1, sourceImage.PixelHeight)));
        double dispW = Math.Max(40, Math.Round(sourceImage.PixelWidth * scale));
        double dispH = Math.Max(40, Math.Round(sourceImage.PixelHeight * scale));

        _canvasHost.Width = dispW;
        _canvasHost.Height = dispH;
        _canvasHost.HorizontalAlignment = HorizontalAlignment.Center;
        _canvasHost.VerticalAlignment = VerticalAlignment.Center;
        _canvasHost.Clip = new RectangleGeometry(new Rect(0, 0, dispW, dispH), 9, 9);
        _canvasHost.Children.Add(new Image { Source = sourceImage, Stretch = Stretch.Fill, Width = dispW, Height = dispH });
        _drawCanvas.Width = dispW;
        _drawCanvas.Height = dispH;
        _drawCanvas.Cursor = Cursors.Arrow;
        _selectionOverlay.Width = dispW;
        _selectionOverlay.Height = dispH;
        _canvasHost.Children.Add(_drawCanvas);
        _canvasHost.Children.Add(_selectionOverlay);

        _drawCanvas.MouseLeftButtonDown += OnCanvasDown;
        _drawCanvas.MouseMove += OnCanvasMove;
        _drawCanvas.MouseLeftButtonUp += OnCanvasUp;

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Top drag bar + title + close
        var header = new Grid { Margin = new Thickness(0, 0, 0, 10), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        header.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        header.Children.Add(new TextBlock
        {
            Text = showDimensions
                ? $"Preview  \u00B7  {sourceImage.PixelWidth} \u00D7 {sourceImage.PixelHeight}"
                : "Preview",
            Foreground = ModalChromeBuilder.TextPrimary(false),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var closeBtn = ModalChromeBuilder.CreateCircleIconButton(LucideIcons.CloseX, 12, 12, Close, isLight: false, tooltip: "Close");
        closeBtn.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(closeBtn);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        // Image + Markup Canvas (1:1 crisp on open; scales smoothly when user resizes window)
        var canvasViewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _canvasHost
        };
        var canvasBorder = new Border
        {
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            MinHeight = 180,
            BorderBrush = ModalChromeBuilder.GlassCardRim(false),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x12)),
            Child = canvasViewbox
        };
        Grid.SetRow(canvasBorder, 1);
        layout.Children.Add(canvasBorder);

        // Bottom Toolbar: 3-column Grid so Tools | Colors | Undo NEVER collide with Copy | Save on narrow screenshots
        var toolbar = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 16 });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftGroup.Children.Add(_toolPanel);

        leftGroup.Children.Add(new Border
        {
            Width = 1,
            Height = 18,
            Margin = new Thickness(8, 0, 8, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF))
        });

        leftGroup.Children.Add(_colorPanel);

        leftGroup.Children.Add(new Border
        {
            Width = 1,
            Height = 18,
            Margin = new Thickness(8, 0, 8, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF))
        });

        leftGroup.Children.Add(MakeToolIconButton(LucideIcons.Undo2, false, UndoLast, "Undo"));
        Grid.SetColumn(leftGroup, 0);
        toolbar.Children.Add(leftGroup);

        var rightGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        var copyBtn = MakeActionBtn(LucideIcons.Copy, "Copy", false, ExecuteCopy);
        copyBtn.Margin = new Thickness(0, 0, 6, 0);
        var saveSplitBtn = MakeSaveSplitButton();
        rightGroup.Children.Add(copyBtn);
        rightGroup.Children.Add(saveSplitBtn);
        Grid.SetColumn(rightGroup, 2);
        toolbar.Children.Add(rightGroup);

        Grid.SetRow(toolbar, 2);
        layout.Children.Add(toolbar);

        var shell = new Border
        {
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(14),
            Background = new SolidColorBrush(Color.FromArgb(0xEB, 0x16, 0x16, 0x1C)),
            BorderBrush = ModalChromeBuilder.GlassRimBrush(false),
            BorderThickness = new Thickness(1),
            Child = layout
        };

        MinWidth = 540;
        MinHeight = 260;

        var rootLayer = new Grid();
        rootLayer.Children.Add(shell);
        rootLayer.Children.Add(ModalResizeHelper.CreateResizeOverlay(
            this,
            ModalResizeAxes.Both,
            minWidth: 540,
            minHeight: 260,
            onResized: () => canvasViewbox.StretchDirection = StretchDirection.Both));

        Content = rootLayer;

        RebuildToolbars();
        _ = RunOcrAsync(dispW / Math.Max(1, sourceImage.PixelWidth), dispH / Math.Max(1, sourceImage.PixelHeight));

        SourceInitialized += (_, _) => LiquidGlassHelper.ConfigureOverlayWindow(this, noActivate: false);
        Closed += (_, _) => _onDone();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Handled) return;

            if (e.Key == Key.Escape)
            {
                if (_saveMenuPopup is { IsOpen: true })
                {
                    _saveMenuPopup.IsOpen = false;
                }
                else if (_activeTextBox is not null)
                {
                    CommitActiveTextBox();
                }
                else
                {
                    Close();
                }
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && _activeTextBox is null)
            {
                UndoLast();
                e.Handled = true;
            }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _activeTextBox is null)
            {
                ExecuteCopy();
                e.Handled = true;
            }
            else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && _activeTextBox is null && _activeTool == MarkupTool.SelectText && _ocrWordsDip.Count > 0)
            {
                RenderSelectedWordRange(0, _ocrWordsDip.Count - 1);
                e.Handled = true;
            }
            else if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) ExecuteSaveAs();
                else ExecuteSave();
                e.Handled = true;
            }
            else if (_activeTextBox is null && Keyboard.Modifiers == ModifierKeys.None)
            {
                switch (e.Key)
                {
                    case Key.V: SelectTool(MarkupTool.SelectText); e.Handled = true; break;
                    case Key.P: SelectTool(MarkupTool.Pen); e.Handled = true; break;
                    case Key.H: SelectTool(MarkupTool.Highlighter); e.Handled = true; break;
                    case Key.B: SelectTool(MarkupTool.Box); e.Handled = true; break;
                    case Key.A: SelectTool(MarkupTool.Arrow); e.Handled = true; break;
                    case Key.T: SelectTool(MarkupTool.Text); e.Handled = true; break;
                    case >= Key.D1 and <= Key.D6:
                        int cIdx = e.Key - Key.D1;
                        if (cIdx < Palette.Length)
                        {
                            _activeColor = Palette[cIdx];
                            if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = $"color:{cIdx}";
                            RebuildToolbars();
                            e.Handled = true;
                        }
                        break;
                }
            }
        };

        WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private void RebuildToolbars()
    {
        _toolbarControls.Clear();
        _toolPanel.Children.Clear();

        void AddTool(string key, string icon, MarkupTool tool, string tip)
        {
            var btn = MakeToolIconButton(icon, _activeTool == tool, () => SelectTool(tool), tip);
            _toolbarControls[key] = btn;
            _toolPanel.Children.Add(btn);
        }

        AddTool("tool:SelectText", LucideIcons.TextCursor, MarkupTool.SelectText, "Select Text (V)");
        AddTool("tool:Pen", LucideIcons.PenLine, MarkupTool.Pen, "Pen (P)");
        AddTool("tool:Highlighter", LucideIcons.Highlighter, MarkupTool.Highlighter, "Highlighter (H)");
        AddTool("tool:Box", LucideIcons.Square, MarkupTool.Box, "Box (B)");
        AddTool("tool:Arrow", LucideIcons.ArrowUpRight, MarkupTool.Arrow, "Arrow (A)");
        AddTool("tool:Text", LucideIcons.TypeIcon, MarkupTool.Text, "Add Text (T)");

        _colorPanel.Children.Clear();
        for (int i = 0; i < Palette.Length; i++)
        {
            var col = Palette[i];
            int colorIdx = i;
            bool sel = col == _activeColor;
            var dot = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(2, 0, 2, 0),
                Background = new SolidColorBrush(col),
                BorderBrush = sel ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(sel ? 2 : 1),
                Cursor = Cursors.Hand
            };
            var picked = col;
            void PickColor()
            {
                _activeColor = picked;
                if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = $"color:{colorIdx}";
                RebuildToolbars();
            }
            dot.MouseLeftButtonUp += (_, _) => PickColor();
            KeyboardNavHelper.MakeInteractive(dot, PickColor, isLight: false, accessibleName: $"Color {colorIdx + 1}", cornerRadius: 9, outset: 1.5);
            _toolbarControls[$"color:{colorIdx}"] = dot;
            _colorPanel.Children.Add(dot);
        }

        if (_pendingFocusKey is string key)
        {
            _pendingFocusKey = null;
            if (KeyboardNavHelper.IsKeyboardMode && _toolbarControls.TryGetValue(key, out var target))
            {
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => KeyboardNavHelper.FocusByKeyboard(target));
            }
        }
    }

    private void SelectTool(MarkupTool tool)
    {
        CommitActiveTextBox();
        if (tool != MarkupTool.SelectText) ClearTextSelection();
        _activeTool = tool;
        if (tool == MarkupTool.Highlighter && _activeColor == Palette[0])
        {
            _activeColor = Palette[1]; // Default Yellow for highlighter
        }
        _drawCanvas.Cursor = tool switch
        {
            MarkupTool.SelectText => Cursors.Arrow,
            MarkupTool.Text => Cursors.IBeam,
            _ => Cursors.Cross
        };
        if (KeyboardNavHelper.IsKeyboardMode) _pendingFocusKey = $"tool:{tool}";
        RebuildToolbars();
    }

    private static Border MakeToolIconButton(string lucidePath, bool isActive, Action onClick, string? tooltip = null)
    {
        var fg = isActive ? ModalChromeBuilder.AccentText(false) : ModalChromeBuilder.TextPrimary(false);
        var idle = isActive ? ModalChromeBuilder.AccentFill(false) : Brushes.Transparent;
        var hover = isActive ? ModalChromeBuilder.AccentFill(false) : ModalChromeBuilder.SurfaceHover(false);

        var btn = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(2, 0, 2, 0),
            Background = idle,
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            Child = LucideIcons.Create(lucidePath, 14, fg, 1.9)
        };
        btn.MouseEnter += (_, _) => btn.Background = hover;
        btn.MouseLeave += (_, _) => btn.Background = idle;
        btn.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        KeyboardNavHelper.MakeInteractive(btn, onClick, isLight: false, accessibleName: tooltip, cornerRadius: 14);
        return btn;
    }

    private static Border MakeActionBtn(string lucidePath, string label, bool isPrimary, Action onClick)
    {
        var fg = isPrimary ? ModalChromeBuilder.AccentText(false) : ModalChromeBuilder.TextPrimary(false);
        var idle = isPrimary ? ModalChromeBuilder.AccentFill(false) : ModalChromeBuilder.SurfaceRow(false);
        var hover = isPrimary ? Brushes.White : ModalChromeBuilder.SurfaceHover(false);

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = LucideIcons.Create(lucidePath, 13, fg, 2.0);
        icon.Margin = new Thickness(0, 0, 6, 0);
        row.Children.Add(icon);
        row.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = fg,
            FontSize = 11,
            FontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Border
        {
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 0, 12, 0),
            Background = idle,
            BorderBrush = isPrimary ? Brushes.Transparent : ModalChromeBuilder.GlassCardRim(false),
            BorderThickness = new Thickness(isPrimary ? 0 : 1),
            Cursor = Cursors.Hand,
            Child = row
        };
        btn.MouseEnter += (_, _) => btn.Background = hover;
        btn.MouseLeave += (_, _) => btn.Background = idle;
        btn.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        KeyboardNavHelper.MakeInteractive(btn, onClick, isLight: false, accessibleName: label, cornerRadius: 14);
        return btn;
    }

    private Border MakeSaveSplitButton()
    {
        var fg = ModalChromeBuilder.AccentText(false);
        var idle = ModalChromeBuilder.AccentFill(false);
        var hover = Brushes.White;

        var splitHost = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        // Left half: instant Save
        var leftRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = LucideIcons.Create(LucideIcons.Save, 13, fg, 2.0);
        icon.Margin = new Thickness(0, 0, 6, 0);
        leftRow.Children.Add(icon);
        leftRow.Children.Add(new TextBlock
        {
            Text = "Save",
            Foreground = fg,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        var saveMain = new Border
        {
            Height = 28,
            CornerRadius = new CornerRadius(14, 0, 0, 14),
            Padding = new Thickness(12, 0, 9, 0),
            Background = idle,
            Cursor = Cursors.Hand,
            Child = leftRow
        };
        saveMain.MouseEnter += (_, _) => saveMain.Background = hover;
        saveMain.MouseLeave += (_, _) => saveMain.Background = idle;
        saveMain.MouseLeftButtonUp += (_, e) => { e.Handled = true; ExecuteSave(); };
        KeyboardNavHelper.MakeInteractive(saveMain, ExecuteSave, isLight: false, accessibleName: "Save", cornerRadius: 14, outset: 0.5);

        // Thin divider between Save and dropdown arrow
        var div = new Border
        {
            Width = 1,
            Height = 28,
            Background = new SolidColorBrush(Color.FromArgb(0x28, 0x11, 0x11, 0x16))
        };

        // Right half: dropdown chevron (Save / Save as...)
        var dropTrigger = new Border
        {
            Height = 28,
            CornerRadius = new CornerRadius(0, 14, 14, 0),
            Padding = new Thickness(7, 0, 9, 0),
            Background = idle,
            Cursor = Cursors.Hand,
            ToolTip = "Save options",
            Child = LucideIcons.Create(LucideIcons.ChevronDown, 12, fg, 2.1)
        };
        dropTrigger.MouseEnter += (_, _) => dropTrigger.Background = hover;
        dropTrigger.MouseLeave += (_, _) => dropTrigger.Background = idle;

        var menuPopup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = dropTrigger,
            Placement = PlacementMode.Top,
            VerticalOffset = -6,
            HorizontalOffset = -92,
            AllowsTransparency = true,
            StaysOpen = false
        };
        _saveMenuPopup = menuPopup;

        var menuStack = new StackPanel();
        var saveRow = MakePopupMenuItem("Save", "Ctrl+S", () => { menuPopup.IsOpen = false; ExecuteSave(); });
        var saveAsRow = MakePopupMenuItem("Save as\u2026", "Ctrl+Shift+S", () => { menuPopup.IsOpen = false; ExecuteSaveAs(); });
        menuStack.Children.Add(saveRow);
        menuStack.Children.Add(saveAsRow);

        var menuShell = new Border
        {
            MinWidth = 148,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4),
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1B, 0x1B, 0x22)),
            BorderBrush = ModalChromeBuilder.GlassRimBrush(false),
            BorderThickness = new Thickness(1),
            Child = menuStack
        };
        menuPopup.Child = menuShell;
        KeyboardNavHelper.AttachPopupMenuNavigation(
            menuPopup,
            menuShell,
            [(saveRow, ExecuteSave), (saveAsRow, ExecuteSaveAs)],
            dropTrigger,
            isLight: false,
            initialIndex: 0);

        void ToggleSaveMenu() => menuPopup.IsOpen = !menuPopup.IsOpen;
        dropTrigger.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ToggleSaveMenu();
        };
        KeyboardNavHelper.AttachFocusRing(dropTrigger, isLight: false, cornerRadius: 14, outset: 0.5, accessibleName: "Save options");
        dropTrigger.KeyDown += (_, e) =>
        {
            if (e.Handled) return;
            if (e.Key is Key.Enter or Key.Space or Key.Down or Key.Up)
            {
                e.Handled = true;
                ToggleSaveMenu();
            }
        };

        splitHost.Children.Add(saveMain);
        splitHost.Children.Add(div);
        splitHost.Children.Add(dropTrigger);

        return new Border
        {
            Height = 28,
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            Child = splitHost
        };
    }

    private static Border MakePopupMenuItem(string label, string shortcut, Action onClick)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = ModalChromeBuilder.TextPrimary(false),
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        });

        var scTb = new TextBlock
        {
            Text = shortcut,
            Foreground = ModalChromeBuilder.TextMuted(false),
            FontSize = 9.5,
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(scTb, 1);
        grid.Children.Add(scTb);

        var item = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 6, 9, 6),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = grid
        };
        var hover = ModalChromeBuilder.SurfaceHover(false);
        item.MouseEnter += (_, _) => item.Background = hover;
        item.MouseLeave += (_, _) => { if (!item.IsKeyboardFocused) item.Background = Brushes.Transparent; };
        item.GotKeyboardFocus += (_, _) => { if (KeyboardNavHelper.IsKeyboardMode) item.Background = hover; };
        item.LostKeyboardFocus += (_, _) => { if (!item.IsMouseOver) item.Background = Brushes.Transparent; };
        item.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        return item;
    }

    private void OnCanvasDown(object sender, MouseButtonEventArgs e)
    {
        CommitActiveTextBox();
        _startPt = e.GetPosition(_drawCanvas);

        if (_activeTool == MarkupTool.Text)
        {
            SpawnTextInput(_startPt);
            return;
        }

        if (_activeTool == MarkupTool.SelectText)
        {
            _isDrawing = true;
            _drawCanvas.CaptureMouse();
            _selAnchorIdx = HitTestOcrWord(_startPt, 6.0);
            if (_selAnchorIdx >= 0) RenderSelectedWordRange(_selAnchorIdx, _selAnchorIdx);
            else ClearTextSelection();
            return;
        }

        _isDrawing = true;
        _drawCanvas.CaptureMouse();

        switch (_activeTool)
        {
            case MarkupTool.Pen:
                _activePolyline = new Polyline
                {
                    Stroke = new SolidColorBrush(_activeColor),
                    StrokeThickness = 3,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Points = [_startPt]
                };
                _activeShape = _activePolyline;
                break;

            case MarkupTool.Highlighter:
                if (_ocrWordsDip.Count > 0 && HasWordNear(_startPt, 24))
                {
                    // PDF-style smart OCR text-tracking highlight group
                    _activeHighlightGroup = new Canvas { IsHitTestVisible = false };
                    _activeShape = _activeHighlightGroup;
                    UpdateOcrHighlight(_startPt, _startPt);
                }
                else
                {
                    // Fallback freehand highlighter when dragging over non-text areas
                    _activePolyline = new Polyline
                    {
                        Stroke = new SolidColorBrush(_activeColor),
                        Opacity = 0.20,
                        StrokeThickness = 12,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        StrokeLineJoin = PenLineJoin.Round,
                        Points = [_startPt]
                    };
                    _activeShape = _activePolyline;
                }
                break;

            case MarkupTool.Box:
                var rect = new Rectangle
                {
                    Stroke = new SolidColorBrush(_activeColor),
                    StrokeThickness = 2.5,
                    RadiusX = 4,
                    RadiusY = 4
                };
                Canvas.SetLeft(rect, _startPt.X);
                Canvas.SetTop(rect, _startPt.Y);
                _activeShape = rect;
                break;

            case MarkupTool.Arrow:
                var arrow = new System.Windows.Shapes.Path
                {
                    Stroke = new SolidColorBrush(_activeColor),
                    StrokeThickness = 2.8,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                };
                _activeShape = arrow;
                break;
        }

        if (_activeShape is not null)
        {
            _drawCanvas.Children.Add(_activeShape);
            _undoStack.Add(_activeShape);
        }
    }

    private void OnCanvasMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(_drawCanvas);

        if (!_isDrawing)
        {
            if (_activeTool == MarkupTool.SelectText && _ocrWordsDip.Count > 0)
            {
                _drawCanvas.Cursor = HasWordNear(pos, 6) ? Cursors.IBeam : Cursors.Arrow;
            }
            else if (_activeTool == MarkupTool.Highlighter && _ocrWordsDip.Count > 0)
            {
                _drawCanvas.Cursor = HasWordNear(pos, 10) ? Cursors.IBeam : Cursors.Cross;
            }
            return;
        }

        if (_activeTool == MarkupTool.SelectText)
        {
            _drawCanvas.Cursor = Cursors.IBeam;
            int hit = FindNearestOcrWord(pos);
            if (_selAnchorIdx >= 0 && hit >= 0)
            {
                RenderSelectedWordRange(_selAnchorIdx, hit);
            }
            else if (_selAnchorIdx < 0)
            {
                RenderSelectedWordBox(new Rect(_startPt, pos));
            }
            return;
        }

        if (_activeShape is null) return;

        if (_activeHighlightGroup is not null)
        {
            UpdateOcrHighlight(_startPt, pos);
        }
        else if (_activePolyline is not null)
        {
            _activePolyline.Points.Add(pos);
        }
        else if (_activeShape is Rectangle rect)
        {
            Canvas.SetLeft(rect, Math.Min(_startPt.X, pos.X));
            Canvas.SetTop(rect, Math.Min(_startPt.Y, pos.Y));
            rect.Width = Math.Abs(pos.X - _startPt.X);
            rect.Height = Math.Abs(pos.Y - _startPt.Y);
        }
        else if (_activeShape is System.Windows.Shapes.Path arrow)
        {
            arrow.Data = BuildArrowGeometry(_startPt, pos);
        }
    }

    private void OnCanvasUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDrawing) return;
        _isDrawing = false;
        _drawCanvas.ReleaseMouseCapture();
        _activeShape = null;
        _activePolyline = null;
        _activeHighlightGroup = null;
    }

    private async Task RunOcrAsync(double scaleX, double scaleY)
    {
        var raw = await ScreenshotOcrService.RecognizeWordsAsync(_sourceImage);
        _ocrWordsDip = raw
            .Select(w => new OcrWordBox(
                w.Text,
                new Rect(w.BoundsPx.X * scaleX, w.BoundsPx.Y * scaleY, w.BoundsPx.Width * scaleX, w.BoundsPx.Height * scaleY),
                w.LineIndex))
            .ToList();
    }

    private bool HasWordNear(Point pt, double pad) =>
        _ocrWordsDip.Any(w =>
        {
            var r = w.BoundsPx;
            r.Inflate(pad, pad);
            return r.Contains(pt);
        });

    private void UpdateOcrHighlight(Point start, Point current)
    {
        if (_activeHighlightGroup is null || _ocrWordsDip.Count == 0) return;

        int idxA = FindClosestWordIndex(start);
        int idxB = FindClosestWordIndex(current);
        if (idxA < 0 || idxB < 0) return;

        int lineA = _ocrWordsDip[idxA].LineIndex;
        int lineB = _ocrWordsDip[idxB].LineIndex;

        // Build full visual bounds per OCR line involved
        int minLine = Math.Min(lineA, lineB);
        int maxLine = Math.Max(lineA, lineB);
        var fullLineRects = new Dictionary<int, Rect>();
        foreach (var w in _ocrWordsDip)
        {
            if (w.LineIndex < minLine || w.LineIndex > maxLine) continue;
            if (fullLineRects.TryGetValue(w.LineIndex, out var existing))
            {
                existing.Union(w.BoundsPx);
                fullLineRects[w.LineIndex] = existing;
            }
            else
            {
                fullLineRects[w.LineIndex] = w.BoundsPx;
            }
        }

        var bars = new List<Rect>();
        if (lineA == lineB)
        {
            if (fullLineRects.TryGetValue(lineA, out var lr))
            {
                double x1 = Math.Clamp(Math.Min(start.X, current.X), lr.Left, lr.Right);
                double x2 = Math.Clamp(Math.Max(start.X, current.X), lr.Left, lr.Right);
                double w = Math.Max(4, x2 - x1);
                bars.Add(new Rect(x1, lr.Top, w, lr.Height));
            }
        }
        else
        {
            bool forward = lineA < lineB;
            int firstLine = forward ? lineA : lineB;
            int lastLine = forward ? lineB : lineA;
            double firstX = forward ? start.X : current.X;
            double lastX = forward ? current.X : start.X;

            foreach (var (lineIdx, lr) in fullLineRects.OrderBy(kv => kv.Key))
            {
                double x1 = lineIdx == firstLine ? Math.Clamp(firstX, lr.Left, lr.Right) : lr.Left;
                double x2 = lineIdx == lastLine ? Math.Clamp(lastX, lr.Left, lr.Right) : lr.Right;
                if (x2 - x1 < 2) continue;
                bars.Add(new Rect(x1, lr.Top, x2 - x1, lr.Height));
            }
        }

        _activeHighlightGroup.Children.Clear();
        var fill = new SolidColorBrush(Color.FromArgb(0x30, _activeColor.R, _activeColor.G, _activeColor.B));
        foreach (var rect in bars)
        {
            double barH = Math.Max(4, rect.Height - 1);
            var bar = new Rectangle
            {
                Width = rect.Width + 2,
                Height = barH,
                RadiusX = 2.5,
                RadiusY = 2.5,
                Fill = fill
            };
            Canvas.SetLeft(bar, rect.X - 1);
            Canvas.SetTop(bar, rect.Y + 0.5);
            _activeHighlightGroup.Children.Add(bar);
        }
    }

    private int FindClosestWordIndex(Point pt)
    {
        int bestIdx = -1;
        double bestDist = double.MaxValue;
        for (int i = 0; i < _ocrWordsDip.Count; i++)
        {
            var r = _ocrWordsDip[i].BoundsPx;
            if (r.Contains(pt)) return i;

            double cx = Math.Clamp(pt.X, r.Left, r.Right);
            double cy = Math.Clamp(pt.Y, r.Top, r.Bottom);
            double dx = pt.X - cx;
            double dy = (pt.Y - cy) * 2.2; // Bias slightly toward same line
            double d = dx * dx + dy * dy;
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private void SpawnTextInput(Point pos)
    {
        var tb = new TextBox
        {
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(_activeColor),
            CaretBrush = new SolidColorBrush(_activeColor),
            Background = new SolidColorBrush(Color.FromArgb(0x99, 0x10, 0x10, 0x16)),
            BorderBrush = new SolidColorBrush(_activeColor),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2, 6, 2),
            MinWidth = 80
        };
        Canvas.SetLeft(tb, pos.X);
        Canvas.SetTop(tb, pos.Y - 12);
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitActiveTextBox();
                e.Handled = true;
            }
        };
        _drawCanvas.Children.Add(tb);
        _activeTextBox = tb;
        tb.Focus();
    }

    private void CommitActiveTextBox()
    {
        if (_activeTextBox is null) return;
        var tb = _activeTextBox;
        _activeTextBox = null;

        string text = tb.Text.Trim();
        double x = Canvas.GetLeft(tb);
        double y = Canvas.GetTop(tb);
        _drawCanvas.Children.Remove(tb);

        if (string.IsNullOrEmpty(text)) return;

        var label = new TextBlock
        {
            Text = text,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(_activeColor)
        };
        Canvas.SetLeft(label, x + 6);
        Canvas.SetTop(label, y + 2);
        _drawCanvas.Children.Add(label);
        _undoStack.Add(label);
    }

    private void UndoLast()
    {
        CommitActiveTextBox();
        if (_undoStack.Count == 0) return;
        var last = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _drawCanvas.Children.Remove(last);
    }

    private BitmapSource FlattenResult()
    {
        CommitActiveTextBox();
        var prevVis = _selectionOverlay.Visibility;
        var prevClip = _canvasHost.Clip;
        _selectionOverlay.Visibility = Visibility.Collapsed;
        _canvasHost.Clip = null;
        try
        {
            int w = Math.Max(1, (int)Math.Round(_canvasHost.Width));
            int h = Math.Max(1, (int)Math.Round(_canvasHost.Height));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            _canvasHost.Measure(new Size(w, h));
            _canvasHost.Arrange(new Rect(0, 0, w, h));
            rtb.Render(_canvasHost);
            rtb.Freeze();
            return rtb;
        }
        finally
        {
            _canvasHost.Clip = prevClip;
            _selectionOverlay.Visibility = prevVis;
        }
    }

    private void ExecuteCopy()
    {
        if (!string.IsNullOrWhiteSpace(_selectedText))
        {
            try
            {
                Clipboard.SetText(_selectedText);
                GlassToastWindow.ShowIfEnabled(_settings, _settings.Screenshot.Notification,
                    "Text copied", _selectedText.Length > 48 ? _selectedText[..48] + "\u2026" : _selectedText);
            }
            catch { }
            return;
        }

        var result = FlattenResult();
        ScreenshotCaptureService.CopyToClipboard(result);
        GlassToastWindow.ShowIfEnabled(_settings, _settings.Screenshot.Notification, "Copied to clipboard");
        Close();
    }

    private int HitTestOcrWord(Point pt, double inflate)
    {
        for (int i = 0; i < _ocrWordsDip.Count; i++)
        {
            var r = _ocrWordsDip[i].BoundsPx;
            r.Inflate(inflate, inflate);
            if (r.Contains(pt)) return i;
        }
        return -1;
    }

    private int FindNearestOcrWord(Point pt)
    {
        int direct = HitTestOcrWord(pt, 8.0);
        if (direct >= 0) return direct;
        int best = -1;
        double bestDist = double.MaxValue;
        for (int i = 0; i < _ocrWordsDip.Count; i++)
        {
            var r = _ocrWordsDip[i].BoundsPx;
            double cx = Math.Clamp(pt.X, r.Left, r.Right);
            double cy = Math.Clamp(pt.Y, r.Top, r.Bottom);
            double d = double.Hypot(pt.X - cx, pt.Y - cy);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return bestDist <= 42.0 ? best : -1;
    }

    private void ClearTextSelection()
    {
        _selectionOverlay.Children.Clear();
        _selectedText = string.Empty;
        _selAnchorIdx = -1;
    }

    private void RenderSelectedWordRange(int a, int b)
    {
        int s = Math.Min(a, b), e = Math.Max(a, b);
        var indices = new List<int>(e - s + 1);
        for (int i = s; i <= e; i++) indices.Add(i);
        RenderSelectedWordIndices(indices);
    }

    private void RenderSelectedWordBox(Rect box)
    {
        var indices = new List<int>();
        for (int i = 0; i < _ocrWordsDip.Count; i++)
        {
            if (_ocrWordsDip[i].BoundsPx.IntersectsWith(box)) indices.Add(i);
        }
        RenderSelectedWordIndices(indices);
    }

    private void RenderSelectedWordIndices(List<int> indices)
    {
        _selectionOverlay.Children.Clear();
        if (indices.Count == 0)
        {
            _selectedText = string.Empty;
            return;
        }

        var fill = new SolidColorBrush(Color.FromArgb(0x5C, 0x3B, 0x82, 0xF6));
        var sb = new StringBuilder();
        int lastLine = -1;
        var lineRects = new Dictionary<int, Rect>();

        foreach (int i in indices)
        {
            var w = _ocrWordsDip[i];
            if (lastLine >= 0) sb.Append(w.LineIndex != lastLine ? Environment.NewLine : " ");
            sb.Append(w.Text);
            lastLine = w.LineIndex;

            if (lineRects.TryGetValue(w.LineIndex, out var existing))
            {
                existing.Union(w.BoundsPx);
                lineRects[w.LineIndex] = existing;
            }
            else
            {
                lineRects[w.LineIndex] = w.BoundsPx;
            }
        }

        foreach (var r in lineRects.Values)
        {
            var rect = new Rectangle
            {
                Width = r.Width + 4,
                Height = r.Height + 3,
                RadiusX = 3,
                RadiusY = 3,
                Fill = fill
            };
            Canvas.SetLeft(rect, r.X - 2);
            Canvas.SetTop(rect, r.Y - 1.5);
            _selectionOverlay.Children.Add(rect);
        }

        _selectedText = sb.ToString();
    }

    private void ExecuteSave()
    {
        var result = FlattenResult();
        string path = ScreenshotCaptureService.SaveAndCopy(result, _settings);
        string folderName = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path) ?? "Captures");
        GlassToastWindow.ShowIfEnabled(_settings, _settings.Screenshot.Notification,
            "Screenshot saved", $"Copied \u00B7 {folderName}\\{System.IO.Path.GetFileName(path)}");
        Close();
    }

    private void ExecuteSaveAs()
    {
        var result = FlattenResult();
        Directory.CreateDirectory(_settings.Screenshot.SaveLocation);

        var dlg = new SaveFileDialog
        {
            Title = "Save Screenshot As",
            InitialDirectory = _settings.Screenshot.SaveLocation,
            FileName = $"Winch_{DateTime.Now:yyyyMMdd_HHmmss}.png",
            Filter = "PNG Image (*.png)|*.png|JPEG Image (*.jpg)|*.jpg|Bitmap (*.bmp)|*.bmp",
            DefaultExt = ".png"
        };

        if (dlg.ShowDialog(this) != true) return;

        BitmapEncoder encoder = System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 92 },
            ".bmp" => new BmpBitmapEncoder(),
            _ => new PngBitmapEncoder()
        };
        encoder.Frames.Add(BitmapFrame.Create(result));
        using (var fs = File.Create(dlg.FileName))
        {
            encoder.Save(fs);
        }

        ScreenshotCaptureService.CopyToClipboard(result);
        GlassToastWindow.ShowIfEnabled(_settings, _settings.Screenshot.Notification,
            "Screenshot saved", $"Copied \u00B7 {System.IO.Path.GetFileName(dlg.FileName)}");
        Close();
    }

    private static Geometry BuildArrowGeometry(Point start, Point end)
    {
        var group = new GeometryGroup();
        group.Children.Add(new LineGeometry(start, end));

        double angle = Math.Atan2(end.Y - start.Y, end.X - start.X);
        double headLen = 12;
        var p1 = new Point(end.X - headLen * Math.Cos(angle - Math.PI / 6), end.Y - headLen * Math.Sin(angle - Math.PI / 6));
        var p2 = new Point(end.X - headLen * Math.Cos(angle + Math.PI / 6), end.Y - headLen * Math.Sin(angle + Math.PI / 6));
        group.Children.Add(new LineGeometry(end, p1));
        group.Children.Add(new LineGeometry(end, p2));
        return group;
    }
}
