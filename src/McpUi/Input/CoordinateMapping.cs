namespace McpUi.Input;

internal static class CoordinateMapping
{
    /// <summary>
    /// Converts a virtual-desktop pixel to the 0..65535 range of an absolute SendInput mouse move.
    /// Windows maps the value back with a truncating division (n * extent / 65536), so rounding up here
    /// makes the round trip land on the same pixel.
    /// </summary>
    public static int ToAbsolute(int coord, int origin, int extent)
    {
        long n = ((((long)(coord - origin)) * 65536) + extent - 1) / extent;
        return (int)Math.Clamp(n, 0, 65535);
    }

    /// <summary>The pixel that Windows moves the cursor to for an absolute value.</summary>
    public static int FromAbsolute(int value, int origin, int extent) => origin + (int)(((long)value * extent) / 65536);

    /// <summary>
    /// Converts a pixel of a (possibly scaled) capture image to a virtual-desktop pixel.
    /// The centre of the image pixel is mapped, so every image pixel lands inside the source area.
    /// </summary>
    public static Point ImageToScreen(double px, double py, Rectangle source, int imageWidth, int imageHeight)
    {
        int x = source.X + (int)Math.Floor((px + 0.5) * source.Width / imageWidth);
        int y = source.Y + (int)Math.Floor((py + 0.5) * source.Height / imageHeight);
        x = Math.Clamp(x, source.Left, source.Right - 1);
        y = Math.Clamp(y, source.Top, source.Bottom - 1);
        return new Point(x, y);
    }

    /// <summary>Converts a virtual-desktop pixel to the matching pixel of a capture image.</summary>
    public static Point ScreenToImage(int x, int y, Rectangle source, int imageWidth, int imageHeight) => new(
        (int)Math.Floor((x - source.X + 0.5) * imageWidth / source.Width),
        (int)Math.Floor((y - source.Y + 0.5) * imageHeight / source.Height));
}
