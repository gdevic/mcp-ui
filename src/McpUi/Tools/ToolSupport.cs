using System.Runtime.InteropServices;
using McpUi.Capture;
using McpUi.Desktop;
using McpUi.Safety;
using ModelContextProtocol;
using static McpUi.Native.Win32;

namespace McpUi.Tools;

internal static class ToolSupport
{
    /// <summary>Runs an action that changes the desktop under the safety controller.</summary>
    public static T Guarded<T>(SafetyController safety, CancellationToken ct, Func<SafetyController.ActionScope, T> body)
    {
        using var scope = safety.Begin(ct);
        try
        {
            return body(scope);
        }
        catch (OperationCanceledException) when (safety.IsStopped)
        {
            throw new McpException($"Stopped by the user with the emergency stop ({safety.HotkeyText}) while the action was running. Keys and buttons held by mcp-ui were released.");
        }
        catch (COMException ex)
        {
            throw new McpException($"The operation failed: {ex.Message}");
        }
    }

    /// <summary>Runs a read-only operation, translating COM failures into errors the AI can read.</summary>
    public static T Read<T>(Func<T> body)
    {
        try
        {
            return body();
        }
        catch (COMException ex)
        {
            throw new McpException($"The operation failed: {ex.Message}");
        }
    }

    public static void EnsureInputAllowed(IntPtr hwnd)
    {
        string? reason = Elevation.InputBlockedReason(hwnd);
        if (reason != null)
            throw new McpException(reason);
    }

    public static string Rect(Rectangle r) => $"{r.X},{r.Y},{r.Width}x{r.Height}";

    public static string WindowLabel(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return "no window";
        return $"\"{GetWindowText(hwnd)}\" ({WindowManager.FormatHandle(hwnd)})";
    }

    public sealed record Area(Rectangle Bounds, IntPtr Window, string Description);

    /// <summary>
    /// Works out which part of the desktop a tool means: a region (x, y, width, height, optionally in the
    /// image coordinates of a capture), a window, a monitor, or the whole virtual desktop.
    /// </summary>
    public static Area ResolveArea(CaptureStore captures, string? window, int? monitor, int? x, int? y, int? width, int? height, string? captureId)
    {
        bool anyRegion = x != null || y != null || width != null || height != null;
        if (anyRegion)
        {
            if (x == null || y == null || width == null || height == null)
                throw new McpException("A region needs all of x, y, width and height.");
            if (width <= 0 || height <= 0)
                throw new McpException("width and height must be positive.");
            Rectangle r;
            if (!string.IsNullOrWhiteSpace(captureId))
                r = captures.Get(captureId).ToScreen(x.Value, y.Value, width.Value, height.Value);
            else
                r = new Rectangle(x.Value, y.Value, width.Value, height.Value);
            var clipped = Rectangle.Intersect(r, VirtualScreen);
            if (clipped.Width <= 0 || clipped.Height <= 0)
                throw new McpException($"The region {Rect(r)} is outside the virtual desktop {Rect(VirtualScreen)}.");
            return new Area(clipped, IntPtr.Zero, $"region {Rect(clipped)}");
        }
        if (!string.IsNullOrWhiteSpace(window))
        {
            var h = WindowManager.Resolve(window);
            if (IsIconic(h))
                throw new McpException($"The window {WindowLabel(h)} is minimized. Restore it with set_window_state first.");
            var b = WindowManager.VisibleBounds(h);
            return new Area(b, h, $"window {WindowLabel(h)}");
        }
        if (monitor != null)
        {
            var m = Monitors.Get(monitor.Value);
            return new Area(m.Bounds, IntPtr.Zero, $"monitor {m.Index}{(m.Primary ? " (primary)" : "")}");
        }
        return new Area(VirtualScreen, IntPtr.Zero, "whole desktop");
    }

    /// <summary>Captures an area; a window that is not in front is captured with PrintWindow, so covering windows do not show.</summary>
    public static Bitmap CaptureArea(Area area, string windowMode)
    {
        string mode = windowMode.Trim().ToLowerInvariant();
        if (mode is not ("auto" or "screen" or "print"))
            throw new McpException("window_mode must be auto, screen or print.");
        if (area.Window != IntPtr.Zero && mode != "screen")
        {
            bool inFront = GetForegroundWindow() == area.Window;
            if (mode == "print" || !inFront)
            {
                var printed = ScreenCapturer.CapturePrintWindow(area.Window, area.Bounds);
                if (printed != null && (mode == "print" || !IsMostlyBlack(printed)))
                    return printed;
                printed?.Dispose();
            }
        }
        return ScreenCapturer.CaptureScreen(area.Bounds);
    }

    // Some GPU-rendered windows come back black from PrintWindow.
    private static bool IsMostlyBlack(Bitmap bmp)
    {
        int dark = 0, total = 0;
        for (int iy = 0; iy < 12; iy++)
        {
            for (int ix = 0; ix < 12; ix++)
            {
                var c = bmp.GetPixel(Math.Min(bmp.Width - 1, (bmp.Width * ((2 * ix) + 1)) / 24), Math.Min(bmp.Height - 1, (bmp.Height * ((2 * iy) + 1)) / 24));
                total++;
                if (c.R < 8 && c.G < 8 && c.B < 8)
                    dark++;
            }
        }
        return dark > total * 0.97;
    }

    /// <summary>Runs code on a new STA thread, which the clipboard requires.</summary>
    public static T RunSta<T>(Func<T> body)
    {
        T result = default!;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { result = body(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(TimeSpan.FromSeconds(10)))
            throw new McpException("The clipboard did not respond within 10 seconds; another program may hold it open.");
        if (error is McpException)
            throw error;
        if (error != null)
            throw new McpException($"Clipboard operation failed: {error.Message}");
        return result;
    }
}
