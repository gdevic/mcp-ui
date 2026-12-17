using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using McpUi.Desktop;
using McpUi.Input;
using McpUi.Safety;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using static McpUi.Native.Win32;
using static McpUi.Tools.ToolSupport;

namespace McpUi.Tools;

[McpServerToolType]
internal sealed class WindowTools(SafetyController safety, InputSender input)
{
    private const string WindowHelp = "Window: handle such as 0x1A2B, \"foreground\", \"pid:1234\", \"process:notepad\", \"class:Notepad\" or part of the title.";

    [McpServerTool(Name = "list_windows", Title = "List windows", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the open application windows, front to back: handle, title, process, class, visible bounds in desktop pixels and state.")]
    public string ListWindows(
        [Description("Only windows whose title or process name contains this text.")] string? filter = null,
        [Description("Include every visible top-level window, such as tool windows, untitled windows and hidden store app frames.")] bool include_all = false)
    {
        var list = WindowManager.List(include_all);
        if (!string.IsNullOrWhiteSpace(filter))
        {
            list = list.Where(w => w.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || w.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        var sb = new StringBuilder();
        sb.Append(list.Count).AppendLine(" windows, front to back:");
        foreach (var w in list)
            sb.AppendLine(w.Describe());
        return sb.ToString();
    }

    [McpServerTool(Name = "focus_window", Title = "Focus a window", Destructive = false, OpenWorld = false)]
    [Description("Brings a window to the front and gives it the keyboard focus, restoring it if it is minimized. " + WindowHelp)]
    public string FocusWindow(
        [Description(WindowHelp)] string window,
        CancellationToken cancellationToken = default)
    {
        var h = WindowManager.Resolve(window);
        return Guarded(safety, cancellationToken, _ =>
        {
            EnsureInputAllowed(h);
            bool ok = WindowManager.Focus(h, input);
            if (!ok)
                throw new McpException($"Windows did not let {WindowLabel(h)} come to the foreground. Clicking on the window usually works.");
            return $"Focused {WindowManager.Info(h).Describe()}";
        });
    }

    [McpServerTool(Name = "set_window_state", Title = "Minimize, maximize or restore a window", Destructive = false, OpenWorld = false)]
    [Description("Changes a window's state: minimize, maximize, restore, topmost (always on top), not_topmost, show or hide.")]
    public string SetWindowState(
        [Description(WindowHelp)] string window,
        [Description("minimize, maximize, restore, topmost, not_topmost, show or hide.")] string state,
        CancellationToken cancellationToken = default)
    {
        var h = WindowManager.Resolve(window);
        string s = state.Trim().ToLowerInvariant();
        return Guarded(safety, cancellationToken, _ =>
        {
            switch (s)
            {
                case "minimize": case "minimized": ShowWindow(h, SW_MINIMIZE); break;
                case "maximize": case "maximized": ShowWindow(h, SW_MAXIMIZE); break;
                case "restore": case "normal": ShowWindow(h, SW_RESTORE); break;
                case "show": ShowWindow(h, SW_SHOW); break;
                case "hide": ShowWindow(h, SW_HIDE); break;
                case "topmost":
                    SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    break;
                case "not_topmost":
                    SetWindowPos(h, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    break;
                default:
                    throw new McpException("state must be minimize, maximize, restore, topmost, not_topmost, show or hide.");
            }
            Thread.Sleep(150);
            return $"Window is now: {WindowManager.Info(h).Describe()}";
        });
    }

    [McpServerTool(Name = "move_resize_window", Title = "Move or resize a window", Destructive = false, OpenWorld = false)]
    [Description("Moves and/or resizes a window. The values are the visible frame in desktop pixels, as list_windows reports them; omitted values stay. A maximized window is restored first.")]
    public string MoveResize(
        [Description(WindowHelp)] string window,
        [Description("New left edge.")] int? x = null,
        [Description("New top edge.")] int? y = null,
        [Description("New width.")] int? width = null,
        [Description("New height.")] int? height = null,
        CancellationToken cancellationToken = default)
    {
        if (x == null && y == null && width == null && height == null)
            throw new McpException("Give at least one of x, y, width and height.");
        if (width is <= 0 || height is <= 0)
            throw new McpException("width and height must be positive.");
        var h = WindowManager.Resolve(window);
        return Guarded(safety, cancellationToken, _ =>
        {
            WindowManager.MoveResize(h, x, y, width, height);
            Thread.Sleep(100);
            var info = WindowManager.Info(h);
            string note = "";
            if ((width != null && Math.Abs(info.Bounds.Width - width.Value) > 2) || (height != null && Math.Abs(info.Bounds.Height - height.Value) > 2))
                note = " The window did not take the exact size; it may have a minimum or fixed size.";
            return $"Window is now: {info.Describe()}{note}";
        });
    }

    [McpServerTool(Name = "close_window", Title = "Close a window", Destructive = true, OpenWorld = false)]
    [Description("Asks a window to close, as clicking its X button does. The application may ask to save changes first; then the window stays open and the dialog appears.")]
    public string CloseWindow(
        [Description(WindowHelp)] string window,
        [Description("How long to wait for the window to close, in milliseconds.")] int wait_ms = 3000,
        CancellationToken cancellationToken = default)
    {
        var h = WindowManager.Resolve(window);
        return Guarded(safety, cancellationToken, scope =>
        {
            string label = WindowLabel(h);
            if (!PostMessageW(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
                throw new McpException($"Could not send the close request to {label}. {Elevation.InputBlockedReason(h)}".Trim());
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < Math.Clamp(wait_ms, 0, 30000))
            {
                scope.Checkpoint();
                if (!IsWindow(h) || !IsWindowVisible(h))
                    return $"Closed {label}.";
                Thread.Sleep(100);
            }
            if (!IsWindow(h) || !IsWindowVisible(h))
                return $"Closed {label}.";
            var fg = GetForegroundWindow();
            string dialog = fg != h && GetWindow(fg, GW_OWNER) == h ? $" A dialog is open: {WindowLabel(fg)}." : "";
            return $"{label} is still open; it may be asking to save changes.{dialog} Take a screenshot to see.";
        });
    }

    [McpServerTool(Name = "launch_app", Title = "Start a program", Destructive = false, OpenWorld = true)]
    [Description("Starts a program, document, folder or URL, as the Run dialog (win+r) does: \"notepad\", \"calc\", \"C:\\\\path\\\\app.exe\", " +
        "\"C:\\\\docs\\\\report.docx\", \"https://example.com\", \"ms-settings:\" or \"shell:AppsFolder\\\\<AppUserModelId>\". " +
        "Waits for the new window and returns its handle.")]
    public string Launch(
        [Description("Program, document, folder, URL or shell path.")] string target,
        [Description("Command-line arguments.")] string? arguments = null,
        [Description("Working directory.")] string? working_directory = null,
        [Description("Wait for a new window to appear.")] bool wait_for_window = true,
        [Description("How long to wait for the window, in milliseconds.")] int timeout_ms = 15000,
        [Description("Start elevated. The user has to accept a UAC prompt, and mcp-ui can only control the program if it runs as administrator itself.")] bool run_as_admin = false,
        CancellationToken cancellationToken = default)
    {
        return Guarded(safety, cancellationToken, scope =>
        {
            var r = ProcessLauncher.Launch(target, arguments, working_directory, wait_for_window, Math.Clamp(timeout_ms, 0, 120000), run_as_admin, scope.Token);
            var sb = new StringBuilder();
            sb.Append("Started \"").Append(target).Append('"');
            if (r.ProcessId != null)
                sb.Append(" (pid ").Append(r.ProcessId).Append(')');
            sb.AppendLine(".");
            if (r.Window != null)
                sb.Append("Window: ").AppendLine(r.Window.Describe());
            if (r.Note.Length > 0)
                sb.AppendLine(r.Note);
            return sb.ToString();
        });
    }

    [McpServerTool(Name = "kill_process", Title = "End a process", Destructive = true, OpenWorld = false)]
    [Description("Ends a process immediately, like End task in Task Manager. Unsaved work is lost; prefer close_window. Give pid, or name (without .exe).")]
    public string Kill(
        [Description("Process id.")] int? pid = null,
        [Description("Process name, such as notepad.")] string? name = null,
        [Description("When name matches several processes, end all of them.")] bool all = false,
        CancellationToken cancellationToken = default)
    {
        if ((pid == null) == string.IsNullOrWhiteSpace(name))
            throw new McpException("Give either pid or name.");
        return Guarded(safety, cancellationToken, _ =>
        {
            List<Process> procs;
            if (pid != null)
            {
                try { procs = [Process.GetProcessById(pid.Value)]; }
                catch (ArgumentException) { throw new McpException($"No process has id {pid}."); }
            }
            else
            {
                procs = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name!.Trim())).ToList();
                if (procs.Count == 0)
                    throw new McpException($"No process is named \"{name}\".");
                if (procs.Count > 1 && !all)
                    throw new McpException($"{procs.Count} processes are named \"{name}\" (pids {string.Join(", ", procs.Select(p => p.Id))}). Give a pid, or all=true.");
            }
            var sb = new StringBuilder();
            foreach (var p in procs)
            {
                if (p.Id == Environment.ProcessId)
                    throw new McpException("mcp-ui does not end its own process.");
                try
                {
                    p.Kill(entireProcessTree: false);
                    p.WaitForExit(3000);
                    sb.Append("Ended ").Append(p.ProcessName).Append(" (pid ").Append(p.Id).AppendLine(").");
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException)
                {
                    sb.Append("Could not end pid ").Append(p.Id).Append(": ").Append(e.Message).AppendLine(Elevation.IsElevated ? "" : " (it may be elevated)");
                }
            }
            return sb.ToString();
        });
    }
}
