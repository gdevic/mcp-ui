using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using McpUi.Native;
using static McpUi.Native.Win32;

namespace McpUi.Safety;

// The tray icon and the emergency stop hotkey run on their own STA thread with a message loop.
// The icon is green when idle, orange while the AI sends input and red after an emergency stop.
internal sealed class TrayIcon : IDisposable
{
    private readonly SafetyController safety;
    private readonly string modeText;
    private readonly IReadOnlyList<(string text, Func<string> value)> copyItems;
    private readonly bool showIcon;
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new();
    private Control? invoker;
    private NotifyIcon? icon;
    private Icon? idleIcon, activeIcon, stoppedIcon;
    private ToolStripMenuItem? toggleItem;
    private Mutex? ownerMutex;
    private bool ownsHotkey;
    private IntPtr hook;
    private LowLevelKeyboardProc? hookProc;
    private string lastState = "";

    public TrayIcon(SafetyController safety, string modeText, IReadOnlyList<(string text, Func<string> value)> copyItems, bool showIcon)
    {
        this.safety = safety;
        this.modeText = modeText;
        this.copyItems = copyItems;
        this.showIcon = showIcon;
        thread = new Thread(Run) { IsBackground = true, Name = "mcp-ui tray" };
        thread.SetApartmentState(ApartmentState.STA);
    }

    public Action? QuitRequested { get; set; }

    public bool OwnsHotkey => ownsHotkey;

    public void Start()
    {
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
    }

    public void ShowBalloon(string text)
    {
        var inv = invoker;
        if (inv == null || !inv.IsHandleCreated)
            return;
        try { inv.BeginInvoke(() => icon?.ShowBalloonTip(3000, "mcp-ui", text, ToolTipIcon.Info)); }
        catch (InvalidOperationException) { }
    }

    private void Run()
    {
        invoker = new Control();
        // Reading Handle creates the window, so BeginInvoke works from other threads.
        _ = invoker.Handle;

        if (showIcon)
        {
            idleIcon = MakeIcon(Color.FromArgb(46, 160, 67));
            activeIcon = MakeIcon(Color.FromArgb(230, 140, 20));
            stoppedIcon = MakeIcon(Color.FromArgb(210, 40, 40));

            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem($"mcp-ui {AppInfo.Version} ({modeText})") { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());
            toggleItem = new ToolStripMenuItem("", null, (_, _) => safety.Toggle());
            menu.Items.Add(toggleItem);
            if (copyItems.Count > 0)
            {
                menu.Items.Add(new ToolStripSeparator());
                foreach (var (text, value) in copyItems)
                    menu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => CopyToClipboard(value())));
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Quit mcp-ui", null, (_, _) => QuitRequested?.Invoke()));
            menu.Opening += (_, _) => UpdateMenu();

            icon = new NotifyIcon { Icon = idleIcon, ContextMenuStrip = menu, Visible = true };
            UpdateMenu();
        }

        // Every instance sees the change; the hotkey owner alone shows it, so there is one notification.
        safety.StopChanged += stopped =>
        {
            if (ownsHotkey)
                ShowBalloon(stopped ? "AI input stopped. To resume, right-click the mcp-ui tray icon and choose Resume AI input." : "AI input resumed.");
        };

        var timer = new System.Windows.Forms.Timer { Interval = 150 };
        timer.Tick += (_, _) => Tick();
        timer.Start();

        TryTakeHotkey();
        ready.Set();
        Application.Run();

        timer.Dispose();
        RemoveHook();
        if (icon != null)
        {
            icon.Visible = false;
            icon.Dispose();
        }
    }

    // One instance owns each hotkey, so one key press sets the shared stop state once, and the others
    // take over when the owner exits. Instances started with different hotkeys each have an owner.
    private void TryTakeHotkey()
    {
        if (ownsHotkey)
            return;
        ownerMutex ??= new Mutex(false, @"Local\McpUi.HotkeyOwner." + StopHotkey.Id(safety.Hotkey));
        try
        {
            ownsHotkey = ownerMutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsHotkey = true;
        }
        if (ownsHotkey)
            InstallHook();
    }

    private void InstallHook()
    {
        hookProc = HookCallback;
        hook = SetWindowsHookExW(WH_KEYBOARD_LL, hookProc, GetModuleHandleW(null), 0);
        if (hook == IntPtr.Zero)
        {
            ownsHotkey = false;
            ownerMutex?.ReleaseMutex();
        }
    }

    private void RemoveHook()
    {
        if (hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }
        if (ownsHotkey)
        {
            try { ownerMutex?.ReleaseMutex(); }
            catch (ApplicationException) { }
            ownsHotkey = false;
        }
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static StopHotkey.Mods HeldModifiers()
    {
        var held = StopHotkey.Mods.None;
        if (IsDown(0x11))
            held |= StopHotkey.Mods.Ctrl;
        if (IsDown(0x10))
            held |= StopHotkey.Mods.Shift;
        if (IsDown(0x12))
            held |= StopHotkey.Mods.Alt;
        if (IsDown(0x5B) || IsDown(0x5C))
            held |= StopHotkey.Mods.Win;
        return held;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;
            // Only a physical key press counts: injected events, including those of the AI, are ignored.
            if ((info.flags & LLKHF_INJECTED) == 0 && info.vkCode == safety.Hotkey.Key && StopHotkey.Matches(safety.Hotkey, info.vkCode, HeldModifiers()))
            {
                // The hotkey only stops. Resuming is in the tray menu, so pressing the key twice in a
                // hurry cannot undo the stop.
                if (msg is WM_KEYDOWN or WM_SYSKEYDOWN)
                    safety.Stop();
                // Do not pass the hotkey to the foreground application.
                return new IntPtr(1);
            }
        }
        return CallNextHookEx(hook, nCode, wParam, lParam);
    }

    private int tickCount;

    private void Tick()
    {
        if (!ownsHotkey && (++tickCount % 13) == 0)
            TryTakeHotkey();
        if (icon == null)
            return;
        string state = safety.IsStopped ? "stopped" : safety.IsActive ? "active" : "idle";
        if (state == lastState)
            return;
        lastState = state;
        icon.Icon = state switch { "stopped" => stoppedIcon, "active" => activeIcon, _ => idleIcon };
        string text = state switch
        {
            "stopped" => "mcp-ui: AI input stopped (right-click to resume)",
            "active" => "mcp-ui: AI is using the desktop",
            _ => $"mcp-ui: idle ({safety.HotkeyText} stops AI input)",
        };
        icon.Text = text.Length > 127 ? text[..127] : text;
    }

    private void UpdateMenu()
    {
        if (toggleItem != null)
            toggleItem.Text = safety.IsStopped ? "Resume AI input" : $"Stop AI input\t{safety.HotkeyText}";
    }

    private static void CopyToClipboard(string text)
    {
        try { Clipboard.SetText(text); }
        catch (ExternalException) { }
    }

    private static Icon MakeIcon(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            // A screen with a mouse pointer in front of it.
            using (var body = new SolidBrush(color))
            using (var path = RoundedRect(new Rectangle(1, 3, 30, 22), 5))
                g.FillPath(body, path);
            using (var screen = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
                g.FillRectangle(screen, 5, 7, 22, 14);
            using (var stand = new SolidBrush(color))
                g.FillRectangle(stand, 11, 25, 10, 5);
            var arrow = new[] { new Point(12, 8), new Point(12, 21), new Point(15, 18), new Point(18, 24), new Point(20, 23), new Point(17, 17), new Point(21, 17) };
            using (var fill = new SolidBrush(Color.FromArgb(30, 30, 30)))
                g.FillPolygon(fill, arrow);
        }
        IntPtr h = bmp.GetHicon();
        var result = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return result;
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public void Dispose()
    {
        var inv = invoker;
        if (inv != null && inv.IsHandleCreated)
        {
            try { inv.Invoke(Application.ExitThread); }
            catch (InvalidOperationException) { }
        }
        thread.Join(TimeSpan.FromSeconds(2));
    }
}
