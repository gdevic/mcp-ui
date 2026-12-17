using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol;

namespace McpUi.Desktop;

internal static class ProcessLauncher
{
    public sealed record LaunchResult(int? ProcessId, WindowInfo? Window, string Note);

    /// <summary>
    /// Starts a program, document, folder or URL through the shell, as the Run dialog does, and waits for the
    /// window it opens. Store apps and single-instance programs often show their window in another process,
    /// so any new application window counts, with windows of the started process first.
    /// </summary>
    public static LaunchResult Launch(string target, string? arguments, string? workingDirectory, bool waitForWindow, int timeoutMs, bool runAsAdmin, CancellationToken ct)
    {
        var before = new HashSet<IntPtr>(WindowManager.TopLevelHandles().Where(WindowManager.IsAppWindow));
        var fgBefore = Native.Win32.GetForegroundWindow();

        var psi = new ProcessStartInfo(Environment.ExpandEnvironmentVariables(target.Trim().Trim('"')))
        {
            UseShellExecute = true,
            Arguments = arguments ?? "",
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory))
            psi.WorkingDirectory = Environment.ExpandEnvironmentVariables(workingDirectory);
        if (runAsAdmin)
            psi.Verb = "runas";

        Process? p;
        try
        {
            p = Process.Start(psi);
        }
        catch (Win32Exception e)
        {
            throw new McpException(e.NativeErrorCode == 1223
                ? "The user declined the UAC prompt."
                : $"Could not start \"{target}\": {e.Message}");
        }

        int? pid = null;
        try { pid = p?.Id; }
        catch (InvalidOperationException) { }

        if (!waitForWindow)
            return new LaunchResult(pid, null, "Started; not waiting for a window.");
        if (runAsAdmin)
            return new LaunchResult(pid, null, "Started with a UAC prompt, which the user has to accept. mcp-ui can only control the program if it runs as administrator itself.");

        var sw = Stopwatch.StartNew();
        IntPtr fallback = IntPtr.Zero;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            Thread.Sleep(150);
            var fresh = WindowManager.TopLevelHandles().Where(h => !before.Contains(h) && WindowManager.IsAppWindow(h)).ToList();
            if (pid != null)
            {
                var own = fresh.FirstOrDefault(h => Elevation.ProcessIdOf(h) == pid);
                if (own != IntPtr.Zero)
                    return Done(own, "");
            }
            if (fresh.Count > 0)
            {
                if (fallback == IntPtr.Zero)
                    fallback = fresh[0];
                // Give the started process a moment to show its own window before taking another one.
                if (pid == null || HasExited(p) || sw.ElapsedMilliseconds > 1500)
                    return Done(fresh[0], pid == null || Elevation.ProcessIdOf(fresh[0]) != pid ? "The window belongs to another process (store apps and single-instance programs do this)." : "");
            }
        }

        var fg = Native.Win32.GetForegroundWindow();
        if (fallback != IntPtr.Zero)
            return Done(fallback, "");
        if (fg != fgBefore && fg != IntPtr.Zero)
            return Done(fg, "No new window appeared, but the foreground window changed; an existing instance was probably activated.");
        return new LaunchResult(pid, null, $"Started, but no new window appeared within {timeoutMs} ms. The program may run in the background, may reuse an existing window, or may still be loading.");

        LaunchResult Done(IntPtr h, string note)
        {
            if (p != null && !HasExited(p))
            {
                try { p.WaitForInputIdle(2000); }
                catch (InvalidOperationException) { }
            }
            // A window often appears before its content (store apps load it afterwards), so wait until it stops changing.
            bool settled = WaitUntilStable(h, 400, 5000, ct);
            if (!settled)
                note = (note + " The window was still changing after 5 seconds; it may still be loading.").Trim();
            return new LaunchResult(pid, WindowManager.Info(h), note);
        }
    }

    /// <summary>Waits until the window's area looks the same for stableMs. Returns false on timeout.</summary>
    public static bool WaitUntilStable(IntPtr hwnd, int stableMs, int timeoutMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        uint[]? last = null;
        long since = 0;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            if (!Native.Win32.IsWindow(hwnd))
                return true;
            var bounds = WindowManager.VisibleBounds(hwnd);
            if (bounds.Width <= 0 || bounds.Height <= 0 || Native.Win32.IsIconic(hwnd))
                return true;
            uint[] pixels;
            try
            {
                using var bmp = Capture.ScreenCapturer.CaptureScreen(bounds);
                pixels = Capture.ImageEncoder.Pixels(bmp);
            }
            catch (McpException)
            {
                return true;
            }
            long now = sw.ElapsedMilliseconds;
            if (!Capture.ImageEncoder.LooksUnchanged(last, pixels))
            {
                last = pixels;
                since = now;
            }
            else if (now - since >= stableMs)
            {
                return true;
            }
            Thread.Sleep(100);
        }
        return false;
    }

    private static bool HasExited(Process? p)
    {
        if (p == null)
            return true;
        try { return p.HasExited; }
        catch (InvalidOperationException) { return true; }
        catch (Win32Exception) { return false; }
    }
}
