using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.Screenshot;
using WindowsAssistiveTouch.UI.Modals;

namespace WindowsAssistiveTouch.UI.Overlays;

/// <summary>
/// Zero-UI Live Text overlay (macOS Preview / PDF Viewer style).
/// Freezes the screen cleanly, detects all on-screen text via WinRT OCR, turns cursor to I-Beam over text,
/// and lets the user click-hold-drag to highlight & copy any exact words (Ctrl+C or right-click Copy, Esc to exit).
/// </summary>
public sealed class SelectTextOverlayWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ScreenCaptureFrame _frame;
    private readonly Canvas _selectionLayer = new() { IsHitTestVisible = false };
    private readonly List<OcrWordBox> _words = [];
    private readonly List<Rect> _wordDipRects = [];

    private double _scaleX = 1.0;
    private double _scaleY = 1.0;
    private bool _isSelecting;
    private int _anchorWordIdx = -1;
    private int _currentWordIdx = -1;
    private Point _dragStartDip;
    private string _selectedText = string.Empty;

    public SelectTextOverlayWindow(AppSettings settings, ScreenCaptureFrame frame)
    {
        _settings = settings;
        _frame = frame;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        AllowsTransparency = false;
        Background = Brushes.Black;

        var root = new Grid();
        root.Children.Add(new Image
        {
            Source = frame.Image,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false
        });
        root.Children.Add(_selectionLayer);
        Content = root;

        Loaded += OnLoaded;
        MouseMove += OnMouseMove;
        MouseLeftButtonDown += OnMouseDown;
        MouseLeftButtonUp += OnMouseUp;
        MouseRightButtonUp += OnRightClick;
        KeyDown += OnKeyDown;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget is not null)
        {
            _scaleX = src.CompositionTarget.TransformToDevice.M11;
            _scaleY = src.CompositionTarget.TransformToDevice.M22;
        }

        Left = _frame.OriginX / _scaleX;
        Top = _frame.OriginY / _scaleY;
        Width = _frame.PixelWidth / _scaleX;
        Height = _frame.PixelHeight / _scaleY;

        var detected = await ScreenshotOcrService.RecognizeWordsAsync(_frame.Image);
        _words.Clear();
        _wordDipRects.Clear();
        foreach (var w in detected)
        {
            _words.Add(w);
            _wordDipRects.Add(new Rect(
                w.BoundsPx.X / _scaleX,
                w.BoundsPx.Y / _scaleY,
                w.BoundsPx.Width / _scaleX,
                w.BoundsPx.Height / _scaleY));
        }
    }

    private int HitTestWord(Point dipPt, double inflate = 5.0)
    {
        for (int i = 0; i < _wordDipRects.Count; i++)
        {
            var r = _wordDipRects[i];
            r.Inflate(inflate, inflate);
            if (r.Contains(dipPt)) return i;
        }
        return -1;
    }

    private int FindNearestWord(Point dipPt)
    {
        int direct = HitTestWord(dipPt, 8.0);
        if (direct >= 0) return direct;

        int bestIdx = -1;
        double bestDist = double.MaxValue;
        for (int i = 0; i < _wordDipRects.Count; i++)
        {
            var r = _wordDipRects[i];
            double cx = Math.Clamp(dipPt.X, r.Left, r.Right);
            double cy = Math.Clamp(dipPt.Y, r.Top, r.Bottom);
            double d = double.Hypot(dipPt.X - cx, dipPt.Y - cy);
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
            }
        }
        return bestDist <= 42.0 ? bestIdx : -1;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var pt = e.GetPosition(this);
        if (!_isSelecting)
        {
            Cursor = HitTestWord(pt, 5.0) >= 0 ? Cursors.IBeam : Cursors.Arrow;
            return;
        }

        Cursor = Cursors.IBeam;
        int hit = FindNearestWord(pt);
        if (hit >= 0 && _anchorWordIdx >= 0)
        {
            _currentWordIdx = hit;
            RenderSelectionRange(_anchorWordIdx, _currentWordIdx);
        }
        else if (_anchorWordIdx < 0)
        {
            // Fallback rectangle word selection if drag started on whitespace next to text
            RenderSelectionBox(new Rect(_dragStartDip, pt));
        }
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartDip = e.GetPosition(this);
        _anchorWordIdx = HitTestWord(_dragStartDip, 6.0);
        _currentWordIdx = _anchorWordIdx;
        _isSelecting = true;
        CaptureMouse();

        if (_anchorWordIdx >= 0)
        {
            RenderSelectionRange(_anchorWordIdx, _anchorWordIdx);
        }
        else
        {
            ClearSelection();
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isSelecting) return;
        _isSelecting = false;
        ReleaseMouseCapture();
    }

    private void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_selectedText))
        {
            CopySelectedAndClose();
        }
        else
        {
            Close();
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (!string.IsNullOrWhiteSpace(_selectedText))
            {
                CopySelectedAndClose();
            }
            e.Handled = true;
        }
        else if (e.Key == Key.A && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (_words.Count > 0)
            {
                _anchorWordIdx = 0;
                _currentWordIdx = _words.Count - 1;
                RenderSelectionRange(0, _words.Count - 1);
            }
            e.Handled = true;
        }
    }

    private void ClearSelection()
    {
        _selectionLayer.Children.Clear();
        _selectedText = string.Empty;
    }

    private void RenderSelectionRange(int idxA, int idxB)
    {
        int start = Math.Min(idxA, idxB);
        int end = Math.Max(idxA, idxB);
        var indices = new List<int>(end - start + 1);
        for (int i = start; i <= end; i++) indices.Add(i);
        RenderSelectedIndices(indices);
    }

    private void RenderSelectionBox(Rect box)
    {
        var indices = new List<int>();
        for (int i = 0; i < _wordDipRects.Count; i++)
        {
            if (_wordDipRects[i].IntersectsWith(box)) indices.Add(i);
        }
        RenderSelectedIndices(indices);
    }

    private void RenderSelectedIndices(List<int> indices)
    {
        _selectionLayer.Children.Clear();
        if (indices.Count == 0)
        {
            _selectedText = string.Empty;
            return;
        }

        var highlightFill = new SolidColorBrush(Color.FromArgb(0x5C, 0x3B, 0x82, 0xF6));
        var sb = new StringBuilder();
        int lastLine = -1;

        // Group contiguous words on the same OCR line into clean smooth highlight pills
        var lineGroups = new Dictionary<int, Rect>();
        foreach (int i in indices)
        {
            var w = _words[i];
            var r = _wordDipRects[i];
            if (lastLine >= 0)
            {
                sb.Append(w.LineIndex != lastLine ? Environment.NewLine : " ");
            }
            sb.Append(w.Text);
            lastLine = w.LineIndex;

            if (lineGroups.TryGetValue(w.LineIndex, out var existing))
            {
                existing.Union(r);
                lineGroups[w.LineIndex] = existing;
            }
            else
            {
                lineGroups[w.LineIndex] = r;
            }
        }

        foreach (var rect in lineGroups.Values)
        {
            var pill = new Rectangle
            {
                Width = rect.Width + 4,
                Height = rect.Height + 3,
                RadiusX = 3,
                RadiusY = 3,
                Fill = highlightFill
            };
            Canvas.SetLeft(pill, rect.X - 2);
            Canvas.SetTop(pill, rect.Y - 1.5);
            _selectionLayer.Children.Add(pill);
        }

        _selectedText = sb.ToString();
    }

    private void CopySelectedAndClose()
    {
        try
        {
            Clipboard.SetText(_selectedText);
            GlassToastWindow.ShowIfEnabled(
                _settings,
                _settings.Screenshot.Notification,
                "Text copied",
                _selectedText.Length > 48 ? _selectedText[..48] + "…" : _selectedText);
        }
        catch
        {
            // Clipboard busy
        }
        Close();
    }
}
