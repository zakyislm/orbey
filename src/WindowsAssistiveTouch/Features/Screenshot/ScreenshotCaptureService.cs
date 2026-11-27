using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;

namespace WindowsAssistiveTouch.Features.Screenshot;

public sealed record ScreenCaptureFrame(BitmapSource Image, int OriginX, int OriginY, int PixelWidth, int PixelHeight);

public static class ScreenshotCaptureService
{
    public static ScreenCaptureFrame CaptureVirtualScreen()
    {
        int x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int w = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
        int h = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
        return new ScreenCaptureFrame(CaptureRectPixels(x, y, w, h), x, y, w, h);
    }

    public static BitmapSource CaptureRectPixels(int x, int y, int width, int height)
    {
        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            hBitmap = NativeMethods.CreateCompatibleBitmap(screenDc, width, height);
            oldObj = NativeMethods.SelectObject(memDc, hBitmap);
            NativeMethods.BitBlt(memDc, 0, 0, width, height, screenDc, x, y, NativeMethods.SRCCOPY);

            var bmp = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            return bmp;
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldObj);
            if (hBitmap != IntPtr.Zero) NativeMethods.DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public static BitmapSource CropRegion(BitmapSource source, Int32Rect rect)
    {
        int x = Math.Clamp(rect.X, 0, Math.Max(0, source.PixelWidth - 1));
        int y = Math.Clamp(rect.Y, 0, Math.Max(0, source.PixelHeight - 1));
        int w = Math.Clamp(rect.Width, 1, source.PixelWidth - x);
        int h = Math.Clamp(rect.Height, 1, source.PixelHeight - y);

        var cropped = new CroppedBitmap(source, new Int32Rect(x, y, w, h));
        cropped.Freeze();
        return cropped;
    }

    public static BitmapSource CropFreeForm(BitmapSource source, IReadOnlyList<Point> polygonPx)
    {
        double minX = polygonPx.Min(p => p.X);
        double minY = polygonPx.Min(p => p.Y);
        double maxX = polygonPx.Max(p => p.X);
        double maxY = polygonPx.Max(p => p.Y);

        int x = Math.Clamp((int)Math.Floor(minX), 0, Math.Max(0, source.PixelWidth - 1));
        int y = Math.Clamp((int)Math.Floor(minY), 0, Math.Max(0, source.PixelHeight - 1));
        int w = Math.Clamp((int)Math.Ceiling(maxX - x), 1, source.PixelWidth - x);
        int h = Math.Clamp((int)Math.Ceiling(maxY - y), 1, source.PixelHeight - y);

        var cropped = new CroppedBitmap(source, new Int32Rect(x, y, w, h));

        var figure = new PathFigure
        {
            StartPoint = new Point(polygonPx[0].X - x, polygonPx[0].Y - y),
            IsClosed = true
        };
        for (int i = 1; i < polygonPx.Count; i++)
        {
            figure.Segments.Add(new LineSegment(new Point(polygonPx[i].X - x, polygonPx[i].Y - y), true));
        }

        var clipGeom = new PathGeometry([figure]);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushClip(clipGeom);
            dc.DrawImage(cropped, new Rect(0, 0, w, h));
            dc.Pop();
        }

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>
    /// Captures a scrolling full-page screenshot (up to 4 scroll steps); stops early if the screen stops changing
    /// (falls back to clean fullscreen if the active window has no scrollbar).
    /// </summary>
    public static async Task<BitmapSource> CaptureFullPageAsync()
    {
        var frames = new List<BitmapSource>();
        var first = CaptureVirtualScreen().Image;
        frames.Add(first);

        byte[] prevSample = SampleMiddleBand(first);
        for (int step = 0; step < 3; step++)
        {
            NativeMethods.mouse_event(NativeMethods.MOUSEEVENTF_WHEEL, 0, 0, -600, UIntPtr.Zero);
            await Task.Delay(260);
            var next = CaptureVirtualScreen().Image;
            byte[] nextSample = SampleMiddleBand(next);
            if (SamplesEqual(prevSample, nextSample))
            {
                break; // No scrollbar or reached bottom
            }
            frames.Add(next);
            prevSample = nextSample;
        }

        if (frames.Count == 1) return first;

        int w = frames[0].PixelWidth;
        int totalH = frames.Sum(f => f.PixelHeight);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            int yOffset = 0;
            foreach (var f in frames)
            {
                dc.DrawImage(f, new Rect(0, yOffset, w, f.PixelHeight));
                yOffset += f.PixelHeight;
            }
        }

        var stitched = new RenderTargetBitmap(w, totalH, 96, 96, PixelFormats.Pbgra32);
        stitched.Render(dv);
        stitched.Freeze();
        return stitched;
    }

    public static void CopyToClipboard(BitmapSource image)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetImage(image);
                break;
            }
            catch
            {
                Thread.Sleep(40);
            }
        }
    }

    public static string SavePng(BitmapSource image, AppSettings settings)
    {
        string folder = string.IsNullOrWhiteSpace(settings.Screenshot.SaveLocation)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Captures")
            : settings.Screenshot.SaveLocation;
        Directory.CreateDirectory(folder);

        string fileName = $"Screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png";
        string fullPath = Path.Combine(folder, fileName);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write);
        encoder.Save(fs);

        return fullPath;
    }

    public static string SaveAndCopy(BitmapSource image, AppSettings settings)
    {
        CopyToClipboard(image);
        return SavePng(image, settings);
    }

    private static byte[] SampleMiddleBand(BitmapSource bmp)
    {
        int sampleW = Math.Min(64, bmp.PixelWidth);
        int sampleH = Math.Min(64, bmp.PixelHeight);
        int sx = Math.Max(0, (bmp.PixelWidth - sampleW) / 2);
        int sy = Math.Max(0, (bmp.PixelHeight - sampleH) / 2);
        byte[] buf = new byte[sampleW * sampleH * 4];
        bmp.CopyPixels(new Int32Rect(sx, sy, sampleW, sampleH), buf, sampleW * 4, 0);
        return buf;
    }

    private static bool SamplesEqual(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        int diffs = 0;
        for (int i = 0; i < a.Length; i += 16)
        {
            if (Math.Abs(a[i] - b[i]) > 6) diffs++;
            if (diffs > 12) return false;
        }
        return true;
    }
}
