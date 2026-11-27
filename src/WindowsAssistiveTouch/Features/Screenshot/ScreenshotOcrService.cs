using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace WindowsAssistiveTouch.Features.Screenshot;

public sealed record OcrWordBox(string Text, Rect BoundsPx, int LineIndex);

/// <summary>
/// Built-in Windows 10/11 WinRT OCR engine for PDF-style smart text highlighting on screenshots.
/// </summary>
public static class ScreenshotOcrService
{
    public static async Task<IReadOnlyList<OcrWordBox>> RecognizeWordsAsync(BitmapSource source)
    {
        var results = new List<OcrWordBox>();
        try
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                ?? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
            if (engine is null) return results;

            // Encode BitmapSource to in-memory BMP (fastest, lossless for OCR)
            byte[] bmpBytes;
            var encoder = new BmpBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                bmpBytes = ms.ToArray();
            }

            using var ras = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bmpBytes);
                await writer.StoreAsync();
            }
            ras.Seek(0);

            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras);
            using var softBmp = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            var ocrResult = await engine.RecognizeAsync(softBmp);

            int lineIdx = 0;
            foreach (var line in ocrResult.Lines)
            {
                foreach (var word in line.Words)
                {
                    var r = word.BoundingRect;
                    results.Add(new OcrWordBox(word.Text, new Rect(r.X, r.Y, r.Width, r.Height), lineIdx));
                }
                lineIdx++;
            }
        }
        catch
        {
            // OCR unavailable or no language pack installed; caller falls back to freehand highlighter
        }

        return results;
    }
}
