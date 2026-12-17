using System.Globalization;
using System.Text;
using McpUi.Native;
using ModelContextProtocol;
using static McpUi.Native.Win32;

namespace McpUi.Desktop;

internal sealed record WindowInfo(
    IntPtr Handle,
    string Title,
    string ClassName,
    uint ProcessId,
    string ProcessName,
    Rectangle Bounds,
    string State,
    bool Foreground,
    bool Topmost,
    bool Responding,
    int IntegrityLevel)
{
    public string HandleText => WindowManager.FormatHandle(Handle);

    public string Describe()
    {
        var sb = new StringBuilder();
        sb.Append(HandleText).Append(" \"").Append(Title).Append("\" ");
        sb.Append(ProcessName).Append(" pid=").Append(ProcessId);
        sb.Append(" class=").Append(ClassName);
        sb.Append(" bounds=").Append(Bounds.X).Append(',').Append(Bounds.Y).Append(',').Append(Bounds.Width).Append('x').Append(Bounds.Height);
        sb.Append(' ').Append(State);
        if (Foreground)
            sb.Append(" foreground");
        if (Topmost)
            sb.Append(" topmost");
        if (!Responding)
            sb.Append(" not-responding");
        if (IntegrityLevel > Elevation.OwnLevel)
            sb.Append(" elevated(input-blocked)");
        return sb.ToString();
    }
}

internal static class WindowManager
{
    public static string FormatHandle(IntPtr h) => "0x" + h.ToInt64().ToString("X", CultureInfo.InvariantCulture);

    /// <summary>The visible bounds of a window, without the invisible resize borders of Windows 10 and 11.</summary>
    public static Rectangle VisibleBounds(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, System.Runtime.InteropServices.Marshal.SizeOf<RECT>()) == 0 && r.Width > 0)
            return r.ToRectangle();
        GetWindowRect(hwnd, out r);
        return r.ToRectangle();
    }

    public static bool IsCloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    public static string StateOf(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd))
            return "hidden";
        if (IsIconic(hwnd))
            return "minimized";
        if (IsZoomed(hwnd))
            return "maximized";
        return "normal";
    }

    public static WindowInfo Info(IntPtr hwnd)
    {
        uint pid = Elevation.ProcessIdOf(hwnd);
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        return new WindowInfo(
            hwnd,
            GetWindowText(hwnd),
            GetClassName(hwnd),
            pid,
            Path.GetFileNameWithoutExtension(Elevation.ProcessName(pid)),
            VisibleBounds(hwnd),
            StateOf(hwnd),
            GetForegroundWindow() == hwnd,
            (ex & WS_EX_TOPMOST) != 0,
            !IsHungAppWindow(hwnd),
            Elevation.GetLevel(pid));
    }

    /// <summary>Top-level windows in z-order, front to back.</summary>
    public static List<IntPtr> TopLevelHandles()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    /// <summary>
    /// Whether a top-level window is one a user would see as an application window: visible, not cloaked
    /// (hidden store apps and windows on other virtual desktops are cloaked), not a tool window, with a title.
    /// </summary>
    public static bool IsAppWindow(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || IsCloaked(hwnd))
            return false;
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0)
            return false;
        if (GetWindowTextLengthW(hwnd) == 0)
            return false;
        var b = VisibleBounds(hwnd);
        return b.Width > 1 && b.Height > 1;
    }

    public static List<WindowInfo> List(bool includeAll)
    {
        var result = new List<WindowInfo>();
        foreach (var h in TopLevelHandles())
        {
            if (includeAll ? IsWindowVisible(h) : IsAppWindow(h))
                result.Add(Info(h));
        }
        return result;
    }

    /// <summary>
    /// Finds a window from a handle ("0x1A2B" or decimal), "foreground", "pid:1234", "process:notepad",
    /// "class:Notepad" or part of the title. When several match, the frontmost wins.
    /// </summary>
    public static IntPtr Resolve(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec) || spec.Trim().Equals("foreground", StringComparison.OrdinalIgnoreCase))
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero)
                throw new McpException("There is no foreground window.");
            return fg;
        }
        string s = spec.Trim();
        var found = TryResolve(s);
        if (found != IntPtr.Zero)
            return found;
        throw new McpException($"No window matches \"{s}\". Use list_windows to see the open windows.");
    }

    public static IntPtr TryResolve(string s)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex))
        {
            var h = new IntPtr(hex);
            if (!IsWindow(h))
                throw new McpException($"Window handle {s} does not exist (any more).");
            return h;
        }
        if (s.All(char.IsDigit) && long.TryParse(s, out long dec) && IsWindow(new IntPtr(dec)))
            return new IntPtr(dec);

        Func<IntPtr, bool> match;
        if (s.StartsWith("pid:", StringComparison.OrdinalIgnoreCase) && uint.TryParse(s[4..], out uint pid))
        {
            match = h => Elevation.ProcessIdOf(h) == pid;
        }
        else if (s.StartsWith("process:", StringComparison.OrdinalIgnoreCase))
        {
            string name = Path.GetFileNameWithoutExtension(s[8..].Trim());
            match = h => Path.GetFileNameWithoutExtension(Elevation.ProcessName(Elevation.ProcessIdOf(h))).Equals(name, StringComparison.OrdinalIgnoreCase);
        }
        else if (s.StartsWith("class:", StringComparison.OrdinalIgnoreCase))
        {
            string cls = s[6..].Trim();
            match = h => GetClassName(h).Equals(cls, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            string title = s.StartsWith("title:", StringComparison.OrdinalIgnoreCase) ? s[6..].Trim() : s;
            match = h => GetWindowText(h).Contains(title, StringComparison.OrdinalIgnoreCase);
        }

        var handles = TopLevelHandles();
        // Prefer application windows, then any visible window.
        foreach (var h in handles)
        {
            if (IsAppWindow(h) && match(h))
                return h;
        }
        foreach (var h in handles)
        {
            if (IsWindowVisible(h) && match(h))
                return h;
        }
        return IntPtr.Zero;
    }

    /// <summary>The top-level window under a desktop point.</summary>
    public static IntPtr WindowAt(Point p)
    {
        var h = WindowFromPoint(new POINT(p.X, p.Y));
        return h == IntPtr.Zero ? h : GetAncestor(h, GA_ROOT);
    }

    /// <summary>Brings a window to the foreground and gives it the keyboard focus. Returns whether it worked.</summary>
    public static bool Focus(IntPtr hwnd, Input.InputSender input)
    {
        if (IsIconic(hwnd))
            ShowWindow(hwnd, SW_RESTORE);
        if (GetForegroundWindow() == hwnd)
            return true;

        SetForegroundWindow(hwnd);
        if (WaitForeground(hwnd))
            return true;

        // Windows lets the process that sent the last input event change the foreground window.
        // An unassigned virtual key (0xE8) makes mcp-ui that process without side effects.
        input.Send(Input.InputSender.KeyInput(0xE8, true), Input.InputSender.KeyInput(0xE8, false));
        SetForegroundWindow(hwnd);
        if (WaitForeground(hwnd))
            return true;

        // Attach to the input queue of the current foreground thread, which also lifts the restriction.
        uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint own = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != own && AttachThreadInput(own, fgThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
                AttachThreadInput(own, fgThread, false);
        }
        if (WaitForeground(hwnd))
            return true;

        // Last resort: minimizing and restoring activates the window.
        ShowWindow(hwnd, SW_MINIMIZE);
        ShowWindow(hwnd, SW_RESTORE);
        return WaitForeground(hwnd);
    }

    private static bool WaitForeground(IntPtr hwnd)
    {
        for (int i = 0; i < 10; i++)
        {
            var fg = GetForegroundWindow();
            if (fg == hwnd || GetAncestor(fg, GA_ROOTOWNER) == hwnd)
                return true;
            Thread.Sleep(20);
        }
        return false;
    }

    /// <summary>Moves and sizes a window so that its visible frame has the given bounds.</summary>
    public static void MoveResize(IntPtr hwnd, int? x, int? y, int? width, int? height)
    {
        if (IsIconic(hwnd) || IsZoomed(hwnd))
            ShowWindow(hwnd, SW_RESTORE);
        GetWindowRect(hwnd, out var wr);
        var visible = VisibleBounds(hwnd);
        // The window rectangle includes invisible resize borders around the visible frame.
        int left = visible.X - wr.Left, top = visible.Y - wr.Top;
        int right = wr.Right - visible.Right, bottom = wr.Bottom - visible.Bottom;

        int nx = (x ?? visible.X) - left;
        int ny = (y ?? visible.Y) - top;
        int nw = (width ?? visible.Width) + left + right;
        int nh = (height ?? visible.Height) + top + bottom;
        uint flags = SWP_NOZORDER | SWP_NOACTIVATE;
        if (width == null && height == null)
            flags |= SWP_NOSIZE;
        if (!SetWindowPos(hwnd, IntPtr.Zero, nx, ny, nw, nh, flags))
            throw new McpException($"Windows refused to move the window (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}). {Elevation.InputBlockedReason(hwnd)}".Trim());
    }
}
