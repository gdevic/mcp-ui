using System.Drawing.Imaging;
using McpUi.Native;
using ModelContextProtocol;
using static McpUi.Native.Win32;

namespace McpUi.Capture;

internal sealed record MonitorInfo(int Index, string DeviceName, bool Primary, Rectangle Bounds, Rectangle WorkArea, int Dpi)
{
    public int ScalePercent => (int)Math.Round(Dpi * 100.0 / 96);
}

internal static class Monitors
{
    public static IReadOnlyList<MonitorInfo> All()
    {
        var screens = Screen.AllScreens;
        var list = new List<MonitorInfo>(screens.Length);
        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            var center = new POINT(s.Bounds.X + (s.Bounds.Width / 2), s.Bounds.Y + (s.Bounds.Height / 2));
            IntPtr mon = MonitorFromPoint(center, MONITOR_DEFAULTTONEAREST);
            int dpi = GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out uint dx, out _) == 0 ? (int)dx : 96;
            list.Add(new MonitorInfo(i, s.DeviceName.TrimStart('\\', '.'), s.Primary, s.Bounds, s.WorkingArea, dpi));
        }
        return list;
    }

    public static MonitorInfo Get(int index)
    {
        var all = All();
        if (index < 0 || index >= all.Count)
            throw new McpException($"There is no monitor {index}; monitors are numbered 0 to {all.Count - 1}. Use list_monitors.");
        return all[index];
    }
}

// GDI capture. BitBlt from the screen DC returns the composed desktop that the user sees, including
// layered windows such as menus and tooltips (CAPTUREBLT). Copying into a DIB section avoids the extra
// copies that GDI+ makes when it hands out a device context for a Bitmap.
internal static class ScreenCapturer
{
    public static unsafe Bitmap CaptureScreen(Rectangle area)
    {
        var vs = VirtualScreen;
        var clipped = Rectangle.Intersect(area, vs);
        if (clipped.Width <= 0 || clipped.Height <= 0)
            throw new McpException($"The area {Format(area)} is outside the virtual desktop {Format(vs)}.");

        int w = area.Width, h = area.Height;
        var header = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screen);
        IntPtr dib = CreateDIBSection(screen, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero)
        {
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screen);
            throw new McpException($"Could not allocate a {w}x{h} capture buffer.");
        }
        IntPtr old = SelectObject(memDc, dib);
        try
        {
            // A DIB section starts zeroed, so parts outside the desktop stay black.
            if (!BitBlt(memDc, clipped.X - area.X, clipped.Y - area.Y, clipped.Width, clipped.Height, screen, clipped.X, clipped.Y, SRCCOPY | CAPTUREBLT))
            {
                int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                throw new McpException($"Screen capture failed (error {err}). {Desktop.Elevation.SecureDesktopReason()}".Trim());
            }
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                long rowBytes = (long)w * 4;
                for (int y = 0; y < h; y++)
                    Buffer.MemoryCopy((byte*)bits + (y * rowBytes), (byte*)data.Scan0 + ((long)y * data.Stride), data.Stride, rowBytes);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return bmp;
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(dib);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>
    /// Captures a window with PrintWindow, which also works when the window is covered by others.
    /// The result is cropped to the visible frame (without the invisible resize borders).
    /// </summary>
    public static Bitmap? CapturePrintWindow(IntPtr hwnd, Rectangle visibleBounds)
    {
        if (!GetWindowRect(hwnd, out var wr))
            return null;
        var full = wr.ToRectangle();
        if (full.Width <= 0 || full.Height <= 0)
            return null;
        using var whole = new Bitmap(full.Width, full.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(whole))
        {
            IntPtr hdc = g.GetHdc();
            bool ok;
            try { ok = PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT); }
            finally { g.ReleaseHdc(hdc); }
            if (!ok)
                return null;
        }
        var crop = Rectangle.Intersect(new Rectangle(visibleBounds.X - full.X, visibleBounds.Y - full.Y, visibleBounds.Width, visibleBounds.Height),
            new Rectangle(0, 0, full.Width, full.Height));
        if (crop.Width <= 0 || crop.Height <= 0)
            return null;
        return whole.Clone(crop, PixelFormat.Format32bppRgb);
    }

    public static string Format(Rectangle r) => $"{r.X},{r.Y},{r.Width}x{r.Height}";
}
