using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using McpUi.Automation;
using McpUi.Capture;
using McpUi.Desktop;
using McpUi.Safety;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using static McpUi.Tools.ToolSupport;

namespace McpUi.Tools;

[McpServerToolType]
internal sealed class ClipboardTools(SafetyController safety)
{
    [McpServerTool(Name = "clipboard_get", Title = "Read the clipboard", ReadOnly = true, OpenWorld = false)]
    [Description("Returns what is on the clipboard: text, a list of copied files, or an image.")]
    public IEnumerable<ContentBlock> Get()
    {
        return RunSta<List<ContentBlock>>(() =>
        {
            var blocks = new List<ContentBlock>();
            if (Clipboard.ContainsText())
            {
                string t = Clipboard.GetText();
                blocks.Add(new TextContentBlock { Text = t.Length > 200_000 ? t[..200_000] + "\n(truncated)" : t });
            }
            if (Clipboard.ContainsFileDropList())
            {
                StringCollection files = Clipboard.GetFileDropList();
                blocks.Add(new TextContentBlock { Text = "Files:\n" + string.Join("\n", files.Cast<string>()) });
            }
            if (Clipboard.ContainsImage())
            {
                using var img = Clipboard.GetImage();
                if (img != null)
                {
                    using var bmp = new Bitmap(img);
                    var size = ImageEncoder.FitSize(bmp.Width, bmp.Height, 1568, 1_150_000);
                    using var scaled = size == bmp.Size ? new Bitmap(bmp) : ImageEncoder.Resize(bmp, size);
                    var (data, mime) = ImageEncoder.Encode(scaled, "png", 0);
                    blocks.Add(ImageContentBlock.FromBytes(data, mime));
                    blocks.Add(new TextContentBlock { Text = $"Clipboard image, {img.Width}x{img.Height} pixels." });
                }
            }
            if (blocks.Count == 0)
                blocks.Add(new TextContentBlock { Text = "The clipboard is empty or holds a format mcp-ui does not read." });
            return blocks;
        });
    }

    [McpServerTool(Name = "clipboard_set", Title = "Put text on the clipboard", Destructive = true, OpenWorld = false)]
    [Description("Puts text on the clipboard, replacing what is there.")]
    public string Set(
        [Description("The text.")] string text,
        CancellationToken cancellationToken = default)
    {
        return Guarded(safety, cancellationToken, _ =>
        {
            RunSta(() =>
            {
                if (text.Length == 0)
                    Clipboard.Clear();
                else
                    Clipboard.SetText(text);
                return true;
            });
            return $"Put {text.Length} characters on the clipboard.";
        });
    }
}

[McpServerToolType]
internal sealed class MiscTools(SafetyController safety, CaptureStore captures, UiaService uia, ServerContext context)
{
    [McpServerTool(Name = "wait", Title = "Wait", ReadOnly = true, OpenWorld = false)]
    [Description("Waits a number of milliseconds, for example for an animation or a page to load. Prefer wait_for when you know what to wait for.")]
    public async Task<string> Wait(
        [Description("Milliseconds, up to 60000.")] int milliseconds,
        CancellationToken cancellationToken = default)
    {
        int ms = Math.Clamp(milliseconds, 0, 60000);
        await Task.Delay(ms, cancellationToken);
        return $"Waited {ms} ms.";
    }

    [McpServerTool(Name = "wait_for", Title = "Wait for a condition", ReadOnly = true, OpenWorld = false)]
    [Description("Waits until something happens on the screen, checking several times a second. Conditions: " +
        "window (a window matching window appears), window_gone (it closes), " +
        "element (a control matching name / automation_id / control_type appears in window), element_gone, " +
        "text (OCR finds text in the area), stable (the area stops changing for stable_ms, for example after loading or an animation; a blinking caret does not count as a change). " +
        "The area for text and stable is x, y, width, height (optionally with capture_id), window, or the whole desktop.")]
    public async Task<string> WaitFor(
        [Description("window, window_gone, element, element_gone, text or stable.")] string condition,
        [Description("Window to wait for, or to search in.")] string? window = null,
        [Description("Element name, substring and case-insensitive.")] string? name = null,
        [Description("Element automation id.")] string? automation_id = null,
        [Description("Element control type.")] string? control_type = null,
        [Description("Text that OCR has to find.")] string? text = null,
        int? x = null,
        int? y = null,
        int? width = null,
        int? height = null,
        string? capture_id = null,
        [Description("Give up after this many milliseconds (up to 120000).")] int timeout_ms = 10000,
        [Description("For stable: how long the area must stay unchanged.")] int stable_ms = 700,
        CancellationToken cancellationToken = default)
    {
        string c = condition.Trim().ToLowerInvariant();
        int timeout = Math.Clamp(timeout_ms, 0, 120000);
        var sw = Stopwatch.StartNew();

        async Task<string> Poll(Func<Task<string?>> check, int intervalMs, string waitingFor)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? done = await check();
                if (done != null)
                    return $"{done} (after {sw.ElapsedMilliseconds} ms)";
                if (sw.ElapsedMilliseconds >= timeout)
                    return $"Timed out after {timeout} ms waiting for {waitingFor}.";
                await Task.Delay(intervalMs, cancellationToken);
            }
        }

        switch (c)
        {
            case "window":
            case "window_gone":
            {
                if (string.IsNullOrWhiteSpace(window))
                    throw new McpException("window is required.");
                bool gone = c == "window_gone";
                return await Poll(() =>
                {
                    IntPtr h;
                    try { h = WindowManager.TryResolve(window); }
                    catch (McpException) { h = IntPtr.Zero; }
                    if (!gone && h != IntPtr.Zero)
                        return Task.FromResult<string?>($"Window appeared: {WindowManager.Info(h).Describe()}");
                    if (gone && h == IntPtr.Zero)
                        return Task.FromResult<string?>($"No window matches \"{window}\" any more.");
                    return Task.FromResult<string?>(null);
                }, 200, gone ? $"\"{window}\" to close" : $"window \"{window}\"");
            }
            case "element":
            case "element_gone":
            {
                if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(automation_id) && string.IsNullOrEmpty(control_type))
                    throw new McpException("Give name, automation_id or control_type.");
                bool gone = c == "element_gone";
                return await Poll(() =>
                {
                    IReadOnlyList<ElementSnapshot> found;
                    try
                    {
                        var root = uia.ElementOfWindow(WindowManager.Resolve(window));
                        found = uia.Find(root, name, automation_id, control_type, null, false, 1, cancellationToken);
                    }
                    catch (McpException)
                    {
                        found = [];
                    }
                    if (!gone && found.Count > 0)
                        return Task.FromResult<string?>($"Element appeared: {found[0].Describe()}");
                    if (gone && found.Count == 0)
                        return Task.FromResult<string?>("The element is gone.");
                    return Task.FromResult<string?>(null);
                }, 300, "the element");
            }
            case "text":
            {
                if (string.IsNullOrWhiteSpace(text))
                    throw new McpException("text is required.");
                return await Poll(async () =>
                {
                    var area = ResolveArea(captures, window, null, x, y, width, height, capture_id);
                    using var bmp = CaptureArea(area, "auto");
                    var r = await OcrReader.RecognizeAsync(bmp, area.Bounds.Location, null, cancellationToken);
                    var line = r.Lines.FirstOrDefault(l => l.Text.Contains(text, StringComparison.OrdinalIgnoreCase));
                    return line == null ? null : $"Found \"{line.Text}\" at {Rect(line.Bounds)}";
                }, 400, $"text \"{text}\"");
            }
            case "stable":
            {
                uint[]? last = null;
                long since = 0;
                int need = Math.Clamp(stable_ms, 100, 30000);
                return await Poll(() =>
                {
                    var area = ResolveArea(captures, window, null, x, y, width, height, capture_id);
                    using var bmp = ScreenCapturer.CaptureScreen(area.Bounds);
                    uint[] pixels = ImageEncoder.Pixels(bmp);
                    long now = sw.ElapsedMilliseconds;
                    if (!ImageEncoder.LooksUnchanged(last, pixels))
                    {
                        last = pixels;
                        since = now;
                        return Task.FromResult<string?>(null);
                    }
                    return Task.FromResult<string?>(now - since >= need ? $"The {area.Description} has not changed for {now - since} ms." : null);
                }, 100, "the area to stop changing");
            }
            default:
                throw new McpException("condition must be window, window_gone, element, element_gone, text or stable.");
        }
    }

    [McpServerTool(Name = "status", Title = "mcp-ui status", ReadOnly = true, OpenWorld = false)]
    [Description("Reports the mcp-ui version, whether it runs elevated, whether the emergency stop is on, the input desktop and the monitors.")]
    public string Status()
    {
        var sb = new StringBuilder();
        sb.Append("mcp-ui ").Append(AppInfo.Version).Append(" (").Append(context.Mode).Append(", pid ").Append(Environment.ProcessId).AppendLine(")");
        sb.Append("Windows ").Append(Environment.OSVersion.Version).AppendLine(Environment.OSVersion.Version.Build >= 22000 ? " (Windows 11)" : " (Windows 10)");
        sb.Append("integrity level: ").Append(Elevation.LevelName(Elevation.OwnLevel))
          .AppendLine(Elevation.IsElevated ? "; can control elevated programs" : "; cannot send input to elevated programs");
        sb.Append("emergency stop: ").Append(safety.IsStopped ? "ON, desktop actions are blocked" : "off").Append(" (hotkey ").Append(safety.HotkeyText).AppendLine(")");
        string? desk = Elevation.InputDesktopName();
        sb.Append("input desktop: ").AppendLine(desk == null ? "secure desktop (UAC prompt or lock screen); no input or capture possible" : desk);
        int awareness = Native.Win32.GetAwarenessFromDpiAwarenessContext(Native.Win32.GetThreadDpiAwarenessContext());
        sb.Append("DPI awareness: ").AppendLine(awareness == 2 ? "per monitor (coordinates are physical pixels)" : $"{awareness} (coordinates may be scaled!)");
        sb.Append("virtual desktop: ").AppendLine(Rect(Native.Win32.VirtualScreen));
        foreach (var m in Monitors.All())
            sb.Append("monitor ").Append(m.Index).Append(m.Primary ? " primary " : " ").Append(Rect(m.Bounds)).Append(' ').Append(m.ScalePercent).AppendLine("%");
        sb.Append("OCR languages: ").AppendLine(string.Join(", ", OcrReader.AvailableLanguages()));
        return sb.ToString();
    }
}

/// <summary>Facts about how this instance runs, shared with the tools.</summary>
internal sealed record ServerContext(string Mode);
