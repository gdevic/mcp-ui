using System.Reflection;

namespace McpUi;

internal static class AppInfo
{
    public const string Name = "mcp-ui";

    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(AppInfo).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";

    public static string DataDirectory
    {
        get
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public const string Instructions = """
        mcp-ui controls the Windows desktop like a user: screenshots, OCR, UI Automation, mouse, keyboard, windows and programs.

        Coordinates: every x and y is a physical pixel of the virtual desktop (all monitors), the same as the source rectangle that screenshot reports. A screenshot may be scaled down; it returns a capture_id. To click something you see in a screenshot, pass that capture_id with the pixel position in the image and mcp-ui converts it. To look closer, take a screenshot of a smaller region: a region at or below the size limit is returned at full resolution.

        Working method: look first (screenshot, or ui_tree / ui_find for exact text and control positions), act, then look again to confirm the result. UI Automation (ui_find, ui_action) is more reliable than clicking pixels when the application supports it; read_text (OCR) reads text that UI Automation cannot see.

        Windows: tools that take a window accept a handle ("0x1A2B"), "foreground", "pid:1234", "process:notepad", "class:Notepad" or part of the title.

        Keyboard: type_text enters text into the focused control. press_keys sends combinations such as "ctrl+s" or a sequence such as "ctrl+a delete". Focus the right window first with focus_window.

        Safety: the user can stop all AI input at any time with an emergency stop hotkey. While it is on, every tool that changes the desktop fails with a "Stopped by the user" error; stop and tell the user, and do not try to work around it. Windows blocks input to elevated (administrator) windows unless mcp-ui itself runs elevated, and nothing can control UAC prompts or the lock screen.
        """;
}
