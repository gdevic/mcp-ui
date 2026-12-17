using McpUi.Capture;
using McpUi.Input;
using ModelContextProtocol;
using Xunit;

namespace McpUi.Tests;

public class CoordinateMappingTests
{
    [Theory]
    [InlineData(0, 0, 2560, 0)]
    [InlineData(1, 0, 2560, 26)]
    [InlineData(1280, 0, 2560, 32768)]
    [InlineData(2559, 0, 2560, 65511)]
    [InlineData(1919, 0, 1920, 65502)]
    [InlineData(-1920, -1920, 4480, 0)]
    [InlineData(0, -1920, 4480, 28087)]
    public void ToAbsoluteMatchesGoldenValues(int coord, int origin, int extent, int expected)
    {
        Assert.Equal(expected, CoordinateMapping.ToAbsolute(coord, origin, extent));
    }

    // Every pixel must survive the round trip through the 0..65535 range of SendInput.
    [Theory]
    [InlineData(0, 1366)]
    [InlineData(0, 1920)]
    [InlineData(0, 2560)]
    [InlineData(0, 3840)]
    [InlineData(-1920, 4480)]
    [InlineData(-2560, 7680)]
    public void AbsoluteRoundTripHitsEveryPixel(int origin, int extent)
    {
        for (int x = origin; x < origin + extent; x++)
            Assert.Equal(x, CoordinateMapping.FromAbsolute(CoordinateMapping.ToAbsolute(x, origin, extent), origin, extent));
    }

    [Theory]
    [InlineData(0, 0, 100, 200)]
    [InlineData(1428, 803, 2659, 1639)]
    [InlineData(714, 402, 1380, 920)]
    [InlineData(0.4, 0.4, 101, 201)]
    [InlineData(-0.4, -0.4, 100, 200)]
    public void ImageToScreenMatchesGoldenValues(double px, double py, int x, int y)
    {
        var source = new Rectangle(100, 200, 2560, 1440);
        Assert.Equal(new Point(x, y), CoordinateMapping.ImageToScreen(px, py, source, 1429, 804));
    }

    [Fact]
    public void ImageToScreenIsIdentityAtFullResolution()
    {
        var source = new Rectangle(-50, 30, 800, 600);
        for (int px = 0; px < 800; px += 7)
            Assert.Equal(new Point(-50 + px, 30 + 10), CoordinateMapping.ImageToScreen(px, 10, source, 800, 600));
    }

    [Fact]
    public void ScreenToImageInvertsImageToScreen()
    {
        var source = new Rectangle(0, 0, 2560, 1440);
        for (int px = 0; px < 1429; px += 13)
        {
            var screen = CoordinateMapping.ImageToScreen(px, 0, source, 1429, 804);
            Assert.Equal(px, CoordinateMapping.ScreenToImage(screen.X, screen.Y, source, 1429, 804).X);
        }
    }

    [Fact]
    public void CaptureRejectsPointsOutsideTheImage()
    {
        var store = new CaptureStore();
        var info = store.Add(new Rectangle(0, 0, 2560, 1440), 1429, 804);
        Assert.Equal(new Point(2559, 1439), info.ToScreen(1428, 803));
        Assert.Throws<McpException>(() => info.ToScreen(1429.5, 10));
        Assert.Throws<McpException>(() => info.ToScreen(10, -1));
        Assert.Throws<McpException>(() => store.Get("c999"));
    }

    [Fact]
    public void CaptureMapsRegions()
    {
        var info = new CaptureStore().Add(new Rectangle(1000, 500, 1000, 500), 500, 250);
        Assert.Equal(new Rectangle(1020, 520, 200, 100), info.ToScreen(10, 10, 100, 50));
        Assert.Equal(new Rectangle(1000, 500, 1000, 500), info.ToScreen(0, 0, 500, 250));
        // A region that reaches past the image edge is clipped to the capture.
        Assert.Equal(new Rectangle(1900, 900, 100, 100), info.ToScreen(450, 200, 100, 100));
        var scaled = new CaptureStore().Add(new Rectangle(0, 0, 2560, 1440), 1429, 804);
        Assert.Equal(new Rectangle(0, 0, 2560, 1440), scaled.ToScreen(0, 0, 1429, 804));
    }
}
