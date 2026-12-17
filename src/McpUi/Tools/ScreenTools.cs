using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using McpUi.Capture;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using static McpUi.Tools.ToolSupport;

namespace McpUi.Tools;

[McpServerToolType]
internal sealed class ScreenTools(CaptureStore captures)
{
    private const string AreaHelp = " Choose the area with x, y, width and height (a region), window, or monitor; with none of them the whole desktop is used.";

    [McpServerTool(Name = "screenshot", Title = "Take a screenshot", ReadOnly = true, Idempotent = false, OpenWorld = false)]
    [Description("Captures the screen, one monitor, one window or a region and returns it as an image with a capture_id. " +
        "The image is scaled down to fit max_size and max_pixels; a small region is returned at full resolution, which is how to zoom in. " +
        "Pass the capture_id with image pixel coordinates to the mouse tools and to region parameters of other tools." + AreaHelp)]
    public IEnumerable<ContentBlock> Screenshot(
        [Description("Region left edge, in desktop pixels, or in image pixels of capture_id.")] int? x = null,
        [Description("Region top edge.")] int? y = null,
        [Description("Region width.")] int? width = null,
        [Description("Region height.")] int? height = null,
        [Description("Interpret the region in the image coordinates of this earlier capture.")] string? capture_id = null,
        [Description("Window to capture: handle, \"foreground\", \"pid:N\", \"process:name\", \"class:name\" or part of the title.")] string? window = null,
        [Description("Monitor index from list_monitors.")] int? monitor = null,
        [Description("Longest image edge in pixels.")] int max_size = 1568,
        [Description("Largest image area in pixels.")] int max_pixels = 1_150_000,
        [Description("png (sharp text) or jpeg (smaller).")] string format = "png",
        [Description("JPEG quality 1-100.")] int quality = 80,
        [Description("For a window: auto (PrintWindow when the window is behind others), screen (what is visible on screen) or print (always PrintWindow).")] string window_mode = "auto")
    {
        var area = ResolveArea(captures, window, monitor, x, y, width, height, capture_id);
        var sw = Stopwatch.StartNew();
        using var raw = CaptureArea(area, window_mode);
        long grabMs = sw.ElapsedMilliseconds;

        var size = ImageEncoder.FitSize(raw.Width, raw.Height, max_size, max_pixels);
        Bitmap image = raw;
        if (size.Width != raw.Width || size.Height != raw.Height)
            image = ImageEncoder.Resize(raw, size);
        byte[] data;
        string mime;
        try
        {
            (data, mime) = ImageEncoder.Encode(image, format, quality);
        }
        finally
        {
            if (!ReferenceEquals(image, raw))
                image.Dispose();
        }
        long totalMs = sw.ElapsedMilliseconds;

        var info = captures.Add(area.Bounds, size.Width, size.Height);
        var text = new StringBuilder();
        text.Append("capture_id=").Append(info.Id).Append(' ').Append(area.Description).AppendLine();
        text.Append("source=").Append(Rect(area.Bounds)).Append(" (desktop pixels) image=").Append(size.Width).Append('x').Append(size.Height);
        if (info.Scale < 0.999)
            text.Append(" scale=").Append(info.Scale.ToString("0.###")).Append(" (desktop = source origin + image / scale)");
        else
            text.Append(" scale=1 (full resolution)");
        text.AppendLine();
        var cursor = Native.Win32.CursorPosition;
        if (area.Bounds.Contains(cursor))
        {
            var ci = Input.CoordinateMapping.ScreenToImage(cursor.X, cursor.Y, area.Bounds, size.Width, size.Height);
            text.Append("mouse cursor at desktop ").Append(cursor.X).Append(',').Append(cursor.Y).Append(" = image ").Append(ci.X).Append(',').Append(ci.Y).AppendLine();
        }
        text.Append("capture ").Append(grabMs).Append(" ms, total ").Append(totalMs).Append(" ms, ").Append(data.Length / 1024).Append(" KB ").Append(mime);

        return
        [
            ImageContentBlock.FromBytes(data, mime),
            new TextContentBlock { Text = text.ToString() },
        ];
    }

    [McpServerTool(Name = "read_text", Title = "Read text with OCR", ReadOnly = true, OpenWorld = false)]
    [Description("Reads the text in an area of the screen with Windows OCR and returns each line with its desktop position. " +
        "Use it for text that UI Automation (ui_tree, ui_find) cannot see, such as images, canvases, games and remote sessions." + AreaHelp)]
    public async Task<string> ReadText(
        [Description("Region left edge, in desktop pixels, or in image pixels of capture_id.")] int? x = null,
        [Description("Region top edge.")] int? y = null,
        [Description("Region width.")] int? width = null,
        [Description("Region height.")] int? height = null,
        [Description("Interpret the region in the image coordinates of this earlier capture.")] string? capture_id = null,
        [Description("Window to read.")] string? window = null,
        [Description("Monitor index from list_monitors.")] int? monitor = null,
        [Description("OCR language tag such as en-US; default is the user's language.")] string? language = null,
        [Description("Also list every word with its position.")] bool include_words = false,
        [Description("Only return lines containing this text (case-insensitive).")] string? find = null,
        CancellationToken cancellationToken = default)
    {
        var area = ResolveArea(captures, window, monitor, x, y, width, height, capture_id);
        using var bmp = CaptureArea(area, "auto");
        var result = await OcrReader.RecognizeAsync(bmp, area.Bounds.Location, language, cancellationToken);
        var sb = new StringBuilder();
        var lines = result.Lines.Where(l => string.IsNullOrEmpty(find) || l.Text.Contains(find, StringComparison.OrdinalIgnoreCase)).ToList();
        sb.Append("OCR (").Append(result.Language).Append(") of ").Append(area.Description).Append(": ").Append(lines.Count).AppendLine(" lines. Positions are desktop pixels x,y,width x height.");
        foreach (var line in lines)
        {
            sb.Append(Rect(line.Bounds)).Append("  ").AppendLine(line.Text);
            if (include_words)
            {
                foreach (var w in line.Words)
                    sb.Append("    ").Append(Rect(w.Bounds)).Append("  ").AppendLine(w.Text);
            }
        }
        if (lines.Count == 0)
            sb.AppendLine(string.IsNullOrEmpty(find) ? "(no text recognized)" : $"(no line contains \"{find}\")");
        return sb.ToString();
    }

    [McpServerTool(Name = "list_monitors", Title = "List monitors", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the monitors with their index, bounds and work area in desktop pixels, and their scaling.")]
    public string ListMonitors()
    {
        var sb = new StringBuilder();
        var vs = Native.Win32.VirtualScreen;
        sb.Append("virtual desktop ").AppendLine(Rect(vs));
        foreach (var m in Monitors.All())
        {
            sb.Append("monitor ").Append(m.Index).Append(m.Primary ? " primary" : "").Append(' ').Append(m.DeviceName)
              .Append(" bounds=").Append(Rect(m.Bounds)).Append(" work_area=").Append(Rect(m.WorkArea))
              .Append(" scale=").Append(m.ScalePercent).Append("% (").Append(m.Dpi).AppendLine(" dpi)");
        }
        return sb.ToString();
    }
}
