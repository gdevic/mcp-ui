using McpUi.Input;
using ModelContextProtocol;

namespace McpUi.Capture;

/// <summary>Where a capture image came from: Source is in virtual-desktop pixels, the image may be scaled.</summary>
internal sealed record CaptureInfo(string Id, Rectangle Source, int ImageWidth, int ImageHeight, DateTime Time)
{
    public double Scale => (double)ImageWidth / Source.Width;

    public Point ToScreen(double px, double py)
    {
        // Allow half a pixel of slack at the edges for rounding by the caller.
        if (px < -0.5 || py < -0.5 || px > ImageWidth - 0.5 || py > ImageHeight - 0.5)
            throw new McpException($"Point ({px}, {py}) is outside capture {Id}, which is {ImageWidth}x{ImageHeight} pixels.");
        return CoordinateMapping.ImageToScreen(px, py, Source, ImageWidth, ImageHeight);
    }

    /// <summary>Maps a rectangle of the image to the desktop area it covers, clipped to the capture.</summary>
    public Rectangle ToScreen(int x, int y, int width, int height)
    {
        if (x >= ImageWidth || y >= ImageHeight || x + width <= 0 || y + height <= 0)
            throw new McpException($"Region {x},{y},{width}x{height} is outside capture {Id}, which is {ImageWidth}x{ImageHeight} pixels.");
        double sx = (double)Source.Width / ImageWidth, sy = (double)Source.Height / ImageHeight;
        int left = Source.X + (int)Math.Floor((x * sx) + 1e-9);
        int top = Source.Y + (int)Math.Floor((y * sy) + 1e-9);
        int right = Source.X + (int)Math.Ceiling(((x + width) * sx) - 1e-9);
        int bottom = Source.Y + (int)Math.Ceiling(((y + height) * sy) - 1e-9);
        return Rectangle.Intersect(Rectangle.FromLTRB(left, top, right, bottom), Source);
    }
}

// Remembers recent captures so that coordinates in their images can be converted to the desktop.
internal sealed class CaptureStore
{
    private const int Capacity = 100;
    private readonly object sync = new();
    private readonly Dictionary<string, CaptureInfo> items = [];
    private readonly Queue<string> order = new();
    private int next;

    public CaptureInfo Add(Rectangle source, int imageWidth, int imageHeight)
    {
        lock (sync)
        {
            var info = new CaptureInfo("c" + (++next), source, imageWidth, imageHeight, DateTime.Now);
            items[info.Id] = info;
            order.Enqueue(info.Id);
            while (order.Count > Capacity)
                items.Remove(order.Dequeue());
            return info;
        }
    }

    public CaptureInfo Get(string id)
    {
        lock (sync)
        {
            if (items.TryGetValue(id.Trim(), out var info))
                return info;
        }
        throw new McpException($"Unknown capture_id \"{id}\". Only the last {Capacity} captures are kept; take a new screenshot.");
    }

    /// <summary>Converts a point to desktop coordinates: through the capture when an id is given, unchanged otherwise.</summary>
    public Point Resolve(string? captureId, double x, double y)
    {
        if (string.IsNullOrWhiteSpace(captureId))
            return new Point((int)Math.Round(x), (int)Math.Round(y));
        return Get(captureId).ToScreen(x, y);
    }
}
