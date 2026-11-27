using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;
using WindowsAssistiveTouch.Features.Screenshot;
using WindowsAssistiveTouch.UI.Theme;

namespace WindowsAssistiveTouch.UI.Modals;

public enum MarkupTool { Pen, Highlighter, Box, Arrow, Text }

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
    private readonly StackPanel _toolPanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _colorPanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<UIElement> _undoStack = [];
    private List<OcrWordBox> _ocrWordsDip = [];

    private MarkupTool _activeTool = MarkupTool.Pen;
    private Color _activeColor = Palette[0];
    private bool _isDrawing;
    private Point _startPt;
    private UIElement? _activeShape;
    private Polyline? _activePolyline;
    private Canvas? _activeHighlightGroup;
    private TextBox? _activeTextBox;

    public ScreenshotEditorWindow(AppSettings settings, BitmapSource sourceImage, Action onDone)
    {
        _settings = settings;
        _sourceImage = sourceImage;
        _onDone = onDone;

        LiquidGlassHelper.AttachGlassChrome(this);
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;

        var area = SystemParameters.WorkArea;
        double maxCanvasW = Math.Min(860, area.Width - 120);
        double maxCanvasH = Math.Min(540, area.Height - 180);
        double scale = Math.Min(1.0, Math.Min(maxCanvasW / Math.Max(1, sourceImage.PixelWidth), maxCanvasH / Math.Max(1, sourceImage.PixelHeight)));
        double dispW = Math.Max(320, Math.Round(sourceImage.PixelWidth * scale));
        double dispH = Math.Max(180, Math.Round(sourceImage.PixelHeight * scale));

        _canvasHost.Width = dispW;
        _canvasHost.Height = dispH;
        _canvasHost.Children.Add(new Image { Source = sourceImage, Stretch = Stretch.Uniform, Width = dispW, Height = dispH });
        _drawCanvas.Width = dispW;
        _drawCanvas.Height = dispH;
        _drawCanvas.Cursor = Cursors.Cross;
        _canvasHost.Children.Add(_drawCanvas);

        _drawCanvas.MouseLeftButtonDown += OnCanvasDown;
        _drawCanvas.MouseMove += OnCanvasMove;
        _drawCanvas.MouseLeftButtonUp += OnCanvasUp;

        var layout = new StackPanel();

        // Top drag bar + title + close
        var header = new Grid { Margin = new Thickness(0, 0, 0, 10), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        header.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        header.Children.Add(new TextBlock
        {
            Text = $"Markup  ·  {sourceImage.PixelWidth} × {sourceImage.PixelHeight}",
            Foreground = ModalChromeBuilder.TextPrimary(false),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var closeBtn = ModalChromeBuilder.CreateCircleIconButton(LucideIcons.CloseX, 12, 12, Close, isLight: false);
        closeBtn.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(closeBtn);
        layout.Children.Add(header);

        // Image + Markup Canvas
        var canvasBorder = new Border
        {
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            BorderBrush = ModalChromeBuilder.GlassCardRim(false),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x12)),
            Child = _canvasHost
        };
        layout.Children.Add(canvasBorder);

        // Bottom Toolbar: Tools | Colors | Undo | Copy | Save
        var toolbar = new Grid { Margin = new Thickness(0, 12, 0, 0) };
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

        leftGroup.Children.Add(MakeToolIconButton(LucideIcons.Undo2, false, UndoLast));
        toolbar.Children.Add(leftGroup);

        var rightGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        var copyBtn = MakeActionBtn(LucideIcons.Copy, "Copy", false, ExecuteCopy);
        copyBtn.Margin = new Thickness(0, 0, 6, 0);
        var saveBtn = MakeActionBtn(LucideIcons.Save, "Save", true, ExecuteSave);
        rightGroup.Children.Add(copyBtn);
        rightGroup.Children.Add(saveBtn);
        toolbar.Children.Add(rightGroup);

        layout.Children.Add(toolbar);

        var shell = new Border
        {
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14),
            Background = new SolidColorBrush(Color.FromArgb(0xEB, 0x16, 0x16, 0x1C)),
            BorderBrush = ModalChromeBuilder.GlassRimBrush(false),
            BorderThickness = new Thickness(1),
            Child = layout
        };

        Content = shell;

        RebuildToolbars();
        _ = RunOcrAsync(dispW / Math.Max(1, sourceImage.PixelWidth), dispH / Math.Max(1, sourceImage.PixelHeight));

        SourceInitialized += (_, _) => LiquidGlassHelper.ConfigureOverlayWindow(this, noActivate: false);
        Closed += (_, _) => _onDone();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (_activeTextBox is not null) CommitActiveTextBox();
                else Close();
            }
            else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
            {
                UndoLast();
                e.Handled = true;
            }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _activeTextBox is null)
            {
                ExecuteCopy();
                e.Handled = true;
            }
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                ExecuteSave();
                e.Handled = true;
            }
        };

        WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private void RebuildToolbars()
    {
        _toolPanel.Children.Clear();
        _toolPanel.Children.Add(MakeToolIconButton(LucideIcons.PenLine, _activeTool == MarkupTool.Pen, () => SelectTool(MarkupTool.Pen)));
        _toolPanel.Children.Add(MakeToolIconButton(LucideIcons.Highlighter, _activeTool == MarkupTool.Highlighter, () => SelectTool(MarkupTool.Highlighter)));
        _toolPanel.Children.Add(MakeToolIconButton(LucideIcons.Square, _activeTool == MarkupTool.Box, () => SelectTool(MarkupTool.Box)));
        _toolPanel.Children.Add(MakeToolIconButton(LucideIcons.ArrowUpRight, _activeTool == MarkupTool.Arrow, () => SelectTool(MarkupTool.Arrow)));
        _toolPanel.Children.Add(MakeToolIconButton(LucideIcons.TypeIcon, _activeTool == MarkupTool.Text, () => SelectTool(MarkupTool.Text)));

        _colorPanel.Children.Clear();
        foreach (var col in Palette)
        {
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
            dot.MouseLeftButtonUp += (_, _) => { _activeColor = picked; RebuildToolbars(); };
            _colorPanel.Children.Add(dot);
        }
    }

    private void SelectTool(MarkupTool tool)
    {
        CommitActiveTextBox();
        _activeTool = tool;
        if (tool == MarkupTool.Highlighter && _activeColor == Palette[0])
        {
            _activeColor = Palette[1]; // Default Yellow for highlighter
        }
        _drawCanvas.Cursor = tool == MarkupTool.Text ? Cursors.IBeam : Cursors.Cross;
        RebuildToolbars();
    }

    private static Border MakeToolIconButton(string lucidePath, bool isActive, Action onClick)
    {
        var fg = isActive ? ModalChromeBuilder.AccentText(false) : ModalChromeBuilder.TextPrimary(false);
        var idle = isActive ? ModalChromeBuilder.AccentFill(false) : Brushes.Transparent;
        var hover = isActive ? ModalChromeBuilder.AccentFill(false) : ModalChromeBuilder.SurfaceHover(false);

        var btn = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(2, 0, 2, 0),
            Background = idle,
            Cursor = Cursors.Hand,
            Child = LucideIcons.Create(lucidePath, 15, fg, 1.9)
        };
        btn.MouseEnter += (_, _) => btn.Background = hover;
        btn.MouseLeave += (_, _) => btn.Background = idle;
        btn.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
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
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 6, 12, 6),
            Background = idle,
            BorderBrush = isPrimary ? Brushes.Transparent : ModalChromeBuilder.GlassCardRim(false),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = row
        };
        btn.MouseEnter += (_, _) => btn.Background = hover;
        btn.MouseLeave += (_, _) => btn.Background = idle;
        btn.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        return btn;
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
                        Stroke = new SolidColorBrush(Color.FromArgb(0x70, _activeColor.R, _activeColor.G, _activeColor.B)),
                        StrokeThickness = 18,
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
            if (_activeTool == MarkupTool.Highlighter && _ocrWordsDip.Count > 0)
            {
                _drawCanvas.Cursor = HasWordNear(pos, 10) ? Cursors.IBeam : Cursors.Cross;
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

        // Find reading-order start & end word indices (just like PDF viewer text selection)
        int idxA = FindClosestWordIndex(start);
        int idxB = FindClosestWordIndex(current);
        if (idxA < 0 || idxB < 0) return;

        int lo = Math.Min(idxA, idxB);
        int hi = Math.Max(idxA, idxB);

        // Merge consecutive highlighted words on the same line into crisp seamless PDF highlight bars
        var lineRects = new Dictionary<int, Rect>();
        for (int i = lo; i <= hi; i++)
        {
            var w = _ocrWordsDip[i];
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

        _activeHighlightGroup.Children.Clear();
        var fill = new SolidColorBrush(Color.FromArgb(0x66, _activeColor.R, _activeColor.G, _activeColor.B));
        foreach (var rect in lineRects.Values)
        {
            var bar = new Rectangle
            {
                Width = rect.Width + 4,
                Height = rect.Height + 2,
                RadiusX = 3,
                RadiusY = 3,
                Fill = fill
            };
            Canvas.SetLeft(bar, rect.X - 2);
            Canvas.SetTop(bar, rect.Y - 1);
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
        int w = Math.Max(1, (int)Math.Round(_canvasHost.Width));
        int h = Math.Max(1, (int)Math.Round(_canvasHost.Height));
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        _canvasHost.Measure(new Size(w, h));
        _canvasHost.Arrange(new Rect(0, 0, w, h));
        rtb.Render(_canvasHost);
        rtb.Freeze();
        return rtb;
    }

    private void ExecuteCopy()
    {
        var result = FlattenResult();
        ScreenshotCaptureService.CopyToClipboard(result);
        GlassToastWindow.ShowIfEnabled(_settings, _settings.Screenshot.Notification, "Copied to clipboard");
        Close();
    }

    private void ExecuteSave()
    {
        var result = FlattenResult();
        string path = ScreenshotCaptureService.SaveAndCopy(result, _settings);
        string folderName = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path) ?? "Captures");
        GlassToastWindow.ShowIfEnabled(_settings, _settings.Screenshot.Notification,
            "Screenshot saved", $"Copied · {folderName}\\{System.IO.Path.GetFileName(path)}");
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
