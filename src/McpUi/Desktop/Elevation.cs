using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using McpUi.Native;
using static McpUi.Native.Win32;

namespace McpUi.Desktop;

// Windows silently drops input that a program sends to a window of a higher integrity level (UIPI),
// for example from a normal program to an elevated one. These checks find that case before input is sent.
internal static class Elevation
{
    public const int Untrusted = 0x0000;
    public const int Low = 0x1000;
    public const int Medium = 0x2000;
    public const int High = 0x3000;
    public const int System = 0x4000;
    // Used when the token of the target process cannot be opened, which only happens for
    // elevated, system or protected processes.
    public const int Unknown = int.MaxValue;

    private static readonly ConcurrentDictionary<uint, (int level, long ticks)> Cache = new();

    public static readonly int OwnLevel = GetLevel((uint)Environment.ProcessId);
    public static bool IsElevated => OwnLevel >= High;

    public static string LevelName(int level) => level switch
    {
        Unknown => "unknown (probably elevated)",
        >= System => "system",
        >= High => "high (elevated)",
        >= Medium => "medium",
        >= Low => "low",
        _ => "untrusted",
    };

    public static int GetLevel(uint pid)
    {
        long now = Environment.TickCount64;
        if (Cache.TryGetValue(pid, out var c) && now - c.ticks < 5000)
            return c.level;
        int level = QueryLevel(pid);
        Cache[pid] = (level, now);
        return level;
    }

    private static int QueryLevel(uint pid)
    {
        IntPtr proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (proc == IntPtr.Zero)
            return Unknown;
        try
        {
            if (!OpenProcessToken(proc, TOKEN_QUERY, out var token))
                return Unknown;
            try
            {
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out int len);
                if (len <= 0)
                    return Unknown;
                IntPtr buf = Marshal.AllocHGlobal(len);
                try
                {
                    if (!GetTokenInformation(token, TokenIntegrityLevel, buf, len, out _))
                        return Unknown;
                    // TOKEN_MANDATORY_LABEL starts with SID_AND_ATTRIBUTES, whose first field is the SID pointer.
                    IntPtr sid = Marshal.ReadIntPtr(buf);
                    int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                    return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(proc);
        }
    }

    public static uint ProcessIdOf(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    /// <summary>Returns an explanation when input to the window would be blocked, or null when it can receive input.</summary>
    public static string? InputBlockedReason(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return null;
        uint pid = ProcessIdOf(hwnd);
        if (pid == 0 || pid == Environment.ProcessId)
            return null;
        int level = GetLevel(pid);
        if (level <= OwnLevel)
            return null;
        string title = GetWindowText(hwnd);
        string exe = ProcessName(pid);
        return $"The target window \"{title}\" ({exe}, pid {pid}) runs at integrity level {LevelName(level)}, above mcp-ui ({LevelName(OwnLevel)}). " +
               "Windows silently drops input sent to it. Start mcp-ui as administrator to control elevated programs.";
    }

    public static string ProcessName(uint pid)
    {
        string? path = ProcessPath(pid);
        return path == null ? "?" : Path.GetFileName(path);
    }

    /// <summary>The full path of a process's executable, or null when the process cannot be opened.</summary>
    public static string? ProcessPath(uint pid)
    {
        IntPtr proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (proc == IntPtr.Zero)
            return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(proc, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(proc);
        }
    }

    /// <summary>
    /// The name of the desktop that receives input: "Default" normally, "Winlogon" while a UAC prompt,
    /// the lock screen or Ctrl+Alt+Del is shown. Returns null when the input desktop cannot be opened,
    /// which also means the secure desktop is active.
    /// </summary>
    public static string? InputDesktopName()
    {
        IntPtr desk = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
        if (desk == IntPtr.Zero)
            return null;
        try
        {
            var sb = new StringBuilder(256);
            return GetUserObjectInformationW(desk, UOI_NAME, sb, sb.Capacity * 2, out _) ? sb.ToString() : null;
        }
        finally
        {
            CloseDesktop(desk);
        }
    }

    public static string? SecureDesktopReason()
    {
        string? name = InputDesktopName();
        if (name != null && name.Equals("Default", StringComparison.OrdinalIgnoreCase))
            return null;
        return "The secure desktop is active (a UAC prompt, the lock screen or the Ctrl+Alt+Del screen). " +
               "mcp-ui cannot see or control it; the user has to handle it.";
    }
}
