using System.Drawing.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using ModelContextProtocol;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace McpUi.Capture;

internal sealed record OcrWord(string Text, Rectangle Bounds);

internal sealed record OcrLine(string Text, Rectangle Bounds, IReadOnlyList<OcrWord> Words);

internal sealed record OcrOutput(string Language, IReadOnlyList<OcrLine> Lines)
{
    public string FullText => string.Join("\n", Lines.Select(l => l.Text));
}

// Windows built-in OCR (Windows.Media.Ocr). It uses the OCR languages installed with the user's display languages.
internal static class OcrReader
{
    public static IReadOnlyList<string> AvailableLanguages() =>
        OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();

    /// <summary>
    /// Recognizes text in a bitmap whose top-left corner is at origin on the desktop. Bounds in the result
    /// are desktop pixels. Small images are scaled up first, because the engine reads small text poorly.
    /// </summary>
    public static async Task<OcrOutput> RecognizeAsync(Bitmap bitmap, Point origin, string? language, CancellationToken ct)
    {
        OcrEngine? engine;
        if (string.IsNullOrWhiteSpace(language))
        {
            engine = OcrEngine.TryCreateFromUserProfileLanguages();
        }
        else
        {
            var lang = new Windows.Globalization.Language(language);
            if (!OcrEngine.IsLanguageSupported(lang))
                throw new McpException($"OCR language \"{language}\" is not installed. Installed: {string.Join(", ", AvailableLanguages())}.");
            engine = OcrEngine.TryCreateFromLanguage(lang);
        }
        if (engine == null)
            throw new McpException("No OCR language is installed. Add a language with its OCR feature in Windows Settings > Time & Language > Language.");

        double scale = 1.0;
        int longEdge = Math.Max(bitmap.Width, bitmap.Height);
        if (longEdge < 1200)
            scale = Math.Min(3.0, 1200.0 / longEdge);
        int max = (int)OcrEngine.MaxImageDimension;
        if (longEdge * scale > max)
            scale = (double)max / longEdge;

        Bitmap work = bitmap;
        bool owned = false;
        if (Math.Abs(scale - 1.0) > 0.01)
        {
            work = ImageEncoder.Resize(bitmap, new Size(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale))));
            owned = true;
        }

        try
        {
            using var softwareBitmap = ToSoftwareBitmap(work);
            ct.ThrowIfCancellationRequested();
            var result = await engine.RecognizeAsync(softwareBitmap);
            double sx = (double)bitmap.Width / work.Width;
            double sy = (double)bitmap.Height / work.Height;

            Rectangle Map(Windows.Foundation.Rect r) => Rectangle.FromLTRB(
                origin.X + (int)Math.Floor(r.X * sx),
                origin.Y + (int)Math.Floor(r.Y * sy),
                origin.X + (int)Math.Ceiling((r.X + r.Width) * sx),
                origin.Y + (int)Math.Ceiling((r.Y + r.Height) * sy));

            var lines = new List<OcrLine>();
            foreach (var line in result.Lines)
            {
                var words = line.Words.Select(w => new OcrWord(w.Text, Map(w.BoundingRect))).ToList();
                var bounds = words.Count == 0 ? Rectangle.Empty : words.Select(w => w.Bounds).Aggregate(Rectangle.Union);
                lines.Add(new OcrLine(line.Text, bounds, words));
            }
            return new OcrOutput(engine.RecognizerLanguage.LanguageTag, lines);
        }
        finally
        {
            if (owned)
                work.Dispose();
        }
    }

    private static SoftwareBitmap ToSoftwareBitmap(Bitmap bmp)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = bmp.Width * 4;
            var bytes = new byte[stride * bmp.Height];
            for (int y = 0; y < bmp.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + (y * data.Stride), bytes, y * stride, stride);
            return SoftwareBitmap.CreateCopyFromBuffer(bytes.AsBuffer(), BitmapPixelFormat.Bgra8, bmp.Width, bmp.Height, BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }
}
