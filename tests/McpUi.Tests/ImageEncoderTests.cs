using System.Drawing.Imaging;
using McpUi.Capture;
using Xunit;

namespace McpUi.Tests;

public class ImageEncoderTests
{
    [Theory]
    [InlineData(2560, 1440, 1568, 1_150_000, 1429, 804)]
    [InlineData(1920, 1080, 1568, 1_150_000, 1429, 804)]
    [InlineData(3840, 2160, 1568, 0, 1568, 882)]
    [InlineData(1000, 3000, 1568, 0, 522, 1568)]
    [InlineData(800, 500, 1568, 1_150_000, 800, 500)]
    [InlineData(1568, 700, 1568, 0, 1568, 700)]
    [InlineData(5000, 1, 100, 0, 100, 1)]
    public void FitSizeMatchesGoldenValues(int w, int h, int maxEdge, long maxPixels, int ew, int eh)
    {
        Assert.Equal(new Size(ew, eh), ImageEncoder.FitSize(w, h, maxEdge, maxPixels));
    }

    private static Bitmap FromPixels(int w, int h, int[] rgb)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                bmp.SetPixel(x, y, Color.FromArgb(rgb[(y * w) + x]));
        return bmp;
    }

    [Fact]
    public void HalvingAveragesEachTwoByTwoBlock()
    {
        // Each 2x2 block averages to a known colour.
        using var src = FromPixels(4, 2,
        [
            0x000000, 0x646464, 0xFF0000, 0xFF0000,
            0xC8C8C8, 0x646464, 0x0000FF, 0x0000FF,
        ]);
        using var dst = ImageEncoder.Resize(src, new Size(2, 1));
        Assert.Equal(Color.FromArgb(0x64, 0x64, 0x64), Opaque(dst.GetPixel(0, 0)));
        Assert.Equal(Color.FromArgb(0x80, 0x00, 0x80), Opaque(dst.GetPixel(1, 0)));
    }

    [Fact]
    public void FractionalScaleWeighsPartialPixels()
    {
        // Three pixels into two: each output pixel covers 1.5 input pixels.
        using var src = FromPixels(3, 1, [0x000000, 0x969696, 0xFFFFFF]);
        using var dst = ImageEncoder.Resize(src, new Size(2, 1));
        // (0 + 150 * 0.5) / 1.5 = 50 and (150 * 0.5 + 255) / 1.5 = 220.
        Assert.Equal(Color.FromArgb(50, 50, 50), Opaque(dst.GetPixel(0, 0)));
        Assert.Equal(Color.FromArgb(220, 220, 220), Opaque(dst.GetPixel(1, 0)));
    }

    [Fact]
    public void UniformImageStaysUniform()
    {
        using var src = new Bitmap(2560, 1440, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(src))
            g.Clear(Color.FromArgb(17, 130, 240));
        using var dst = ImageEncoder.Resize(src, new Size(1429, 804));
        foreach (var (x, y) in new[] { (0, 0), (1428, 803), (700, 400), (1428, 0) })
            Assert.Equal(Color.FromArgb(17, 130, 240), Opaque(dst.GetPixel(x, y)));
    }

    [Fact]
    public void UnchangedIgnoresFewPixelsAndTheTopByte()
    {
        var a = new uint[10_000];
        var b = (uint[])a.Clone();
        for (int i = 0; i < ImageEncoder.UnchangedPixelLimit; i++)
            b[i] = 0x00FFFFFF;
        Assert.True(ImageEncoder.LooksUnchanged(a, b));
        b[ImageEncoder.UnchangedPixelLimit] = 0x00000001;
        Assert.False(ImageEncoder.LooksUnchanged(a, b));
        var c = a.Select(_ => 0xFF000000u).ToArray();
        Assert.True(ImageEncoder.LooksUnchanged(a, c));
        Assert.False(ImageEncoder.LooksUnchanged(null, a));
    }

    [Theory]
    [InlineData("png", "image/png")]
    [InlineData("jpeg", "image/jpeg")]
    [InlineData("JPG", "image/jpeg")]
    public void EncodesFormats(string format, string mime)
    {
        using var bmp = new Bitmap(16, 16, PixelFormat.Format32bppRgb);
        var (data, type) = ImageEncoder.Encode(bmp, format, 80);
        Assert.Equal(mime, type);
        Assert.True(data.Length > 50);
    }

    private static Color Opaque(Color c) => Color.FromArgb(c.R, c.G, c.B);
}
