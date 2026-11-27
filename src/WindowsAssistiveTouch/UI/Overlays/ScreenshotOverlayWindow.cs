using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WindowsAssistiveTouch.Features.Screenshot;

namespace WindowsAssistiveTouch.UI.Overlays;

public enum ScreenshotOverlayMode { Region, FreeForm }

/// <summary>
/// Full-virtual-screen frozen snipping overlay supporting both Region rectangle and Free Form lasso.
/// </summary>
public sealed class ScreenshotOverlayWindow : Window
{
    private readonly ScreenCaptureFrame _frame;
    private readonly ScreenshotOverlayMode _mode;
    private readonly Action<BitmapSource> _onCaptured;

    private readonly Canvas _canvas = new();
    private readonly RectangleGeometry _fullGeom = new();
    private readonly RectangleGeometry _cutoutGeom = new();
    private readonly Path _veilPath;
    private readonly Rectangle _selectionRect;
    private readonly Polyline _lassoLine;
    private readonly Border _sizeBadge;
    private readonly TextBlock _sizeLabel;

    private bool _isDragging;
    private Point _startDip;
    private readonly List<Point> _lassoPointsDip = [];

    public ScreenshotOverlayWindow(ScreenCaptureFrame frame, ScreenshotOverlayMode mode, Action<BitmapSource> onCaptured)
    {
        _frame = frame;
        _mode = mode;
        _onCaptured = onCaptured;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        Cursor = Cursors.Cross;

        // Place across the entire virtual screen (multi-monitor aware)
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        var root = new Grid();
        root.Children.Add(new Image { Source = frame.Image, Stretch = Stretch.Fill });

        _fullGeom.Rect = new Rect(0, 0, Width, Height);
        _veilPath = new Path
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x7A, 0x00, 0x00, 0x00)),
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, _fullGeom, _cutoutGeom),
            IsHitTestVisible = false
        };
        root.Children.Add(_veilPath);

        _selectionRect = new Rectangle
        {
            Stroke = Brushes.White,
            StrokeThickness = 1.5,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _canvas.Children.Add(_selectionRect);

        _lassoLine = new Polyline
        {
            Stroke = Brushes.White,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _canvas.Children.Add(_lassoLine);

        _sizeLabel = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold
        };
        _sizeBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 3, 7, 3),
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x12, 0x12, 0x18)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = _sizeLabel,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _canvas.Children.Add(_sizeBadge);

        root.Children.Add(_canvas);
        Content = root;

        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        MouseRightButtonUp += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _isDragging = true;
        _startDip = e.GetPosition(_canvas);
        _canvas.CaptureMouse();

        if (_mode == ScreenshotOverlayMode.Region)
        {
            _selectionRect.Visibility = Visibility.Visible;
            _sizeBadge.Visibility = Visibility.Visible;
            UpdateRegionVisual(_startDip);
        }
        else
        {
            _lassoPointsDip.Clear();
            _lassoPointsDip.Add(_startDip);
            _lassoLine.Points = new PointCollection(_lassoPointsDip);
            _lassoLine.Visibility = Visibility.Visible;
        }
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        var pos = e.GetPosition(_canvas);

        if (_mode == ScreenshotOverlayMode.Region)
        {
            UpdateRegionVisual(pos);
        }
        else
        {
            if (_lassoPointsDip.Count == 0 || (_lassoPointsDip[^1] - pos).Length > 3)
            {
                _lassoPointsDip.Add(pos);
                _lassoLine.Points.Add(pos);
            }
        }
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        _canvas.ReleaseMouseCapture();

        double scaleX = _frame.PixelWidth / Math.Max(1, ActualWidth);
        double scaleY = _frame.PixelHeight / Math.Max(1, ActualHeight);

        if (_mode == ScreenshotOverlayMode.Region)
        {
            var end = e.GetPosition(_canvas);
            double x = Math.Min(_startDip.X, end.X);
            double y = Math.Min(_startDip.Y, end.Y);
            double w = Math.Abs(end.X - _startDip.X);
            double h = Math.Abs(end.Y - _startDip.Y);

            Close();
            if (w >= 4 && h >= 4)
            {
                var pxRect = new Int32Rect(
                    (int)Math.Round(x * scaleX),
                    (int)Math.Round(y * scaleY),
                    (int)Math.Round(w * scaleX),
                    (int)Math.Round(h * scaleY));
                _onCaptured(ScreenshotCaptureService.CropRegion(_frame.Image, pxRect));
            }
        }
        else
        {
            Close();
            if (_lassoPointsDip.Count >= 5)
            {
                var ptsPx = _lassoPointsDip.Select(p => new Point(p.X * scaleX, p.Y * scaleY)).ToList();
                _onCaptured(ScreenshotCaptureService.CropFreeForm(_frame.Image, ptsPx));
            }
        }
    }

    private void UpdateRegionVisual(Point currentDip)
    {
        double x = Math.Min(_startDip.X, currentDip.X);
        double y = Math.Min(_startDip.Y, currentDip.Y);
        double w = Math.Abs(currentDip.X - _startDip.X);
        double h = Math.Abs(currentDip.Y - _startDip.Y);

        _cutoutGeom.Rect = new Rect(x, y, w, h);
        Canvas.SetLeft(_selectionRect, x);
        Canvas.SetTop(_selectionRect, y);
        _selectionRect.Width = w;
        _selectionRect.Height = h;

        double scaleX = _frame.PixelWidth / Math.Max(1, ActualWidth);
        double scaleY = _frame.PixelHeight / Math.Max(1, ActualHeight);
        _sizeLabel.Text = $"{(int)Math.Round(w * scaleX)} × {(int)Math.Round(h * scaleY)}";
        Canvas.SetLeft(_sizeBadge, x);
        Canvas.SetTop(_sizeBadge, Math.Max(8, y - 28));
    }
}
