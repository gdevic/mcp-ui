using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using ModelContextProtocol;

namespace McpUi.Capture;

internal static class ImageEncoder
{
    /// <summary>
    /// The size an image is scaled to so that its long edge is at most maxEdge and its area at most maxPixels.
    /// Images are never scaled up.
    /// </summary>
    public static Size FitSize(int width, int height, int maxEdge, long maxPixels)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        double scale = 1.0;
        if (maxEdge > 0)
            scale = Math.Min(scale, (double)maxEdge / Math.Max(width, height));
        if (maxPixels > 0)
            scale = Math.Min(scale, Math.Sqrt((double)maxPixels / ((long)width * height)));
        if (scale >= 1.0)
            return new Size(width, height);
        // The epsilon keeps an exact limit such as 1568 from rounding down to 1567.
        int w = Math.Max(1, (int)Math.Floor((width * scale) + 1e-9));
        int h = Math.Max(1, (int)Math.Floor((height * scale) + 1e-9));
        return new Size(w, h);
    }

    /// <summary>
    /// Scales an image. Downscaling averages the source area under each destination pixel, which keeps
    /// small text legible and is faster than GDI+ bicubic; upscaling uses GDI+ bicubic.
    /// </summary>
    public static Bitmap Resize(Bitmap source, Size size)
    {
        if (size.Width <= source.Width && size.Height <= source.Height)
            return AreaDownscale(source, size.Width, size.Height);
        var result = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(result);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.None;
        using var attributes = new ImageAttributes();
        // Clamp at the edges, so the border pixels are not blended with transparent black.
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(source, new Rectangle(0, 0, size.Width, size.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        return result;
    }

    /// <summary>For each destination pixel along one axis: the first source pixel, how many contribute, and their weights.</summary>
    internal sealed record AxisPlan(int[] Start, int[] Count, float[] Weights, int Stride)
    {
        public static AxisPlan Create(int source, int destination)
        {
            double scale = (double)source / destination;
            int stride = (int)Math.Ceiling(scale) + 1;
            var start = new int[destination];
            var count = new int[destination];
            var weights = new float[destination * stride];
            for (int d = 0; d < destination; d++)
            {
                double a = d * scale, b = a + scale;
                int i0 = (int)a, i1 = Math.Min(source, (int)Math.Ceiling(b));
                start[d] = i0;
                count[d] = i1 - i0;
                for (int i = i0; i < i1; i++)
                    weights[(d * stride) + (i - i0)] = (float)((Math.Min(b, i + 1) - Math.Max(a, i)) / scale);
            }
            return new AxisPlan(start, count, weights, stride);
        }
    }

    private static unsafe Bitmap AreaDownscale(Bitmap source, int dw, int dh)
    {
        int sw = source.Width, sh = source.Height;
        var hp = AxisPlan.Create(sw, dw);
        var vp = AxisPlan.Create(sh, dh);
        var result = new Bitmap(dw, dh, PixelFormat.Format24bppRgb);
        var sd = source.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        var dd = result.LockBits(new Rectangle(0, 0, dw, dh), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            // Horizontal pass: every source row becomes dw pixels, kept as floats.
            var tmp = new float[sh * dw * 3];
            byte* sp = (byte*)sd.Scan0;
            int sstride = sd.Stride;
            Parallel.For(0, sh, y =>
            {
                byte* row = sp + ((long)y * sstride);
                int t = y * dw * 3;
                for (int x = 0; x < dw; x++)
                {
                    float b = 0, g = 0, r = 0;
                    int s = hp.Start[x], n = hp.Count[x], wo = x * hp.Stride;
                    for (int k = 0; k < n; k++)
                    {
                        byte* p = row + ((s + k) * 4);
                        float wgt = hp.Weights[wo + k];
                        b += p[0] * wgt;
                        g += p[1] * wgt;
                        r += p[2] * wgt;
                    }
                    tmp[t++] = b;
                    tmp[t++] = g;
                    tmp[t++] = r;
                }
            });

            // Vertical pass: combine the rows under each destination row.
            byte* dp = (byte*)dd.Scan0;
            int dstride = dd.Stride;
            int rowLen = dw * 3;
            Parallel.For(0, dh, y =>
            {
                int s = vp.Start[y], n = vp.Count[y], wo = y * vp.Stride;
                byte* outRow = dp + ((long)y * dstride);
                var acc = new float[rowLen];
                for (int k = 0; k < n; k++)
                {
                    float wgt = vp.Weights[wo + k];
                    int t = (s + k) * rowLen;
                    for (int i = 0; i < rowLen; i++)
                        acc[i] += tmp[t + i] * wgt;
                }
                for (int i = 0; i < rowLen; i++)
                {
                    float v = acc[i] + 0.5f;
                    outRow[i] = v >= 255f ? (byte)255 : (byte)v;
                }
            });
        }
        finally
        {
            source.UnlockBits(sd);
            result.UnlockBits(dd);
        }
        return result;
    }

    /// <summary>The pixels of an image as 32-bit values, for comparing two captures of the same area.</summary>
    public static unsafe uint[] Pixels(Bitmap bmp)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var result = new uint[bmp.Width * bmp.Height];
            fixed (uint* dst = result)
            {
                for (int y = 0; y < bmp.Height; y++)
                    Buffer.MemoryCopy((byte*)data.Scan0 + ((long)y * data.Stride), dst + ((long)y * bmp.Width), (long)bmp.Width * 4, (long)bmp.Width * 4);
            }
            return result;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    // A blinking text caret changes a few dozen pixels; an area with no more changes than this counts as unchanged.
    public const int UnchangedPixelLimit = 150;

    /// <summary>Whether two captures of the same area look the same, ignoring a blinking caret.</summary>
    public static bool LooksUnchanged(uint[]? a, uint[] b)
    {
        if (a == null || a.Length != b.Length)
            return false;
        int diff = 0;
        for (int i = 0; i < a.Length; i++)
        {
            // The top byte of a 32bpp RGB pixel is undefined.
            if (((a[i] ^ b[i]) & 0x00FFFFFF) != 0 && ++diff > UnchangedPixelLimit)
                return false;
        }
        return true;
    }

    public static (byte[] data, string mimeType) Encode(Bitmap bmp, string format, int quality)
    {
        using var ms = new MemoryStream();
        switch (format.Trim().ToLowerInvariant())
        {
            case "png":
                bmp.Save(ms, ImageFormat.Png);
                return (ms.ToArray(), "image/png");
            case "jpeg":
            case "jpg":
                var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                using (var p = new EncoderParameters(1))
                {
                    p.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 1, 100));
                    bmp.Save(ms, codec, p);
                }
                return (ms.ToArray(), "image/jpeg");
            default:
                throw new McpException($"Unknown image format \"{format}\"; use png or jpeg.");
        }
    }
}
