using System.Runtime.InteropServices;
using McpUi.Native;
using ModelContextProtocol;
using static McpUi.Native.Win32;

namespace McpUi.Input;

// Sends keyboard and mouse input with SendInput and remembers which keys and buttons it holds,
// so that ReleaseAll can let go of them after an emergency stop or an error.
internal sealed class InputSender
{
    // Marks events that mcp-ui injects. The emergency stop hook ignores every injected event anyway.
    public static readonly IntPtr Signature = new(0x4D435055);

    private readonly object heldLock = new();
    private readonly HashSet<ushort> heldKeys = [];
    private readonly HashSet<MouseButton> heldButtons = [];

    public void Send(params INPUT[] inputs)
    {
        if (inputs.Length == 0)
            return;
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
        {
            int err = Marshal.GetLastWin32Error();
            throw new McpException($"Windows accepted {sent} of {inputs.Length} input events (error {err}). Another program may be blocking input, or the secure desktop (a UAC prompt or the lock screen) is active.");
        }
    }

    // ---- Keyboard ----

    public static INPUT KeyInput(ushort vk, bool down)
    {
        uint flags = down ? 0 : KEYEVENTF_KEYUP;
        if (KeyCombo.IsExtended(vk))
            flags |= KEYEVENTF_EXTENDEDKEY;
        ushort scan = (ushort)(MapVirtualKeyW(vk, MAPVK_VK_TO_VSC_EX) & 0xFF);
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = Signature } },
        };
    }

    public static INPUT UnicodeInput(char c, bool down) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = c, dwFlags = KEYEVENTF_UNICODE | (down ? 0 : KEYEVENTF_KEYUP), dwExtraInfo = Signature } },
    };

    public void KeyDown(ushort vk)
    {
        Send(KeyInput(vk, true));
        lock (heldLock)
            heldKeys.Add(vk);
    }

    public void KeyUp(ushort vk)
    {
        Send(KeyInput(vk, false));
        lock (heldLock)
            heldKeys.Remove(vk);
    }

    public void Tap(KeyCombo combo, int holdMs = 0)
    {
        var keys = combo.AllKeys.ToList();
        foreach (var k in keys)
            KeyDown(k);
        try
        {
            if (holdMs > 0)
                Thread.Sleep(holdMs);
        }
        finally
        {
            for (int i = keys.Count - 1; i >= 0; i--)
                KeyUp(keys[i]);
        }
    }

    public IReadOnlyCollection<ushort> HeldKeys
    {
        get
        {
            lock (heldLock)
                return heldKeys.ToList();
        }
    }

    /// <summary>Types text with Unicode key events, which do not depend on the keyboard layout.</summary>
    public void TypeText(string text, int delayMs, CancellationToken ct, Action? checkpoint = null)
    {
        var batch = new List<INPUT>();
        void Flush()
        {
            if (batch.Count == 0)
                return;
            Send(batch.ToArray());
            batch.Clear();
        }

        for (int i = 0; i < text.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            checkpoint?.Invoke();
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                c = '\n';
            }

            if (c == '\n')
            {
                batch.Add(KeyInput(0x0D, true));
                batch.Add(KeyInput(0x0D, false));
            }
            else if (c == '\t')
            {
                batch.Add(KeyInput(0x09, true));
                batch.Add(KeyInput(0x09, false));
            }
            else
            {
                batch.Add(UnicodeInput(c, true));
                batch.Add(UnicodeInput(c, false));
            }

            if (delayMs > 0)
            {
                // Keep a surrogate pair together.
                if (char.IsHighSurrogate(c) && i + 1 < text.Length)
                    continue;
                Flush();
                Thread.Sleep(delayMs);
            }
            else if (batch.Count >= 64 && !char.IsHighSurrogate(c))
            {
                Flush();
            }
        }
        Flush();
    }

    /// <summary>
    /// Waits until the window's thread has worked through the input just sent. SendInput returns when Windows
    /// has queued the events, not when the application has handled them. A sent message is handled each time
    /// the thread returns to its message loop, so a chain of WM_NULL round trips lets the thread take one
    /// queued input message between each pair.
    /// </summary>
    public static void WaitForProcessing(IntPtr hwnd, int inputEvents)
    {
        if (hwnd == IntPtr.Zero)
            return;
        int roundTrips = Math.Min((inputEvents * 2) + 4, 4000);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < roundTrips && sw.ElapsedMilliseconds < 3000; i++)
        {
            if (SendMessageTimeoutW(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 250, out _) == IntPtr.Zero)
                break;
        }
        Thread.Sleep(15);
    }

    // ---- Mouse ----

    public static INPUT MouseInput(uint flags, int dx = 0, int dy = 0, uint data = 0) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Signature } },
    };

    public void MoveTo(int x, int y)
    {
        var vs = VirtualScreen;
        if (!vs.Contains(x, y))
            throw new McpException($"Point ({x}, {y}) is outside the virtual desktop {vs.X},{vs.Y},{vs.Width}x{vs.Height}.");
        int nx = CoordinateMapping.ToAbsolute(x, vs.X, vs.Width);
        int ny = CoordinateMapping.ToAbsolute(y, vs.Y, vs.Height);
        Send(MouseInput(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, nx, ny));
        // The normalized coordinates can round to a neighbouring pixel; put the cursor exactly where asked.
        var p = CursorPosition;
        if (p.X != x || p.Y != y)
            SetCursorPos(x, y);
    }

    public void MoveSmooth(int x, int y, int durationMs, CancellationToken ct, Action? checkpoint = null)
    {
        var start = CursorPosition;
        // Follow the clock rather than counting steps, because Sleep rounds up to the system timer tick.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            checkpoint?.Invoke();
            double t = Math.Min(1.0, sw.Elapsed.TotalMilliseconds / Math.Max(1, durationMs));
            // Ease in and out, like a hand movement.
            double e = t < 0.5 ? 2 * t * t : 1 - (Math.Pow((-2 * t) + 2, 2) / 2);
            MoveTo(start.X + (int)Math.Round((x - start.X) * e), start.Y + (int)Math.Round((y - start.Y) * e));
            if (t >= 1.0)
                break;
            Thread.Sleep(8);
        }
    }

    private static (uint down, uint up, uint data) ButtonFlags(MouseButton b)
    {
        // SendInput addresses the physical buttons; follow the user's "switch primary and secondary buttons" setting.
        bool swapped = GetSystemMetrics(SM_SWAPBUTTON) != 0;
        if (swapped && (b is MouseButton.Left or MouseButton.Right))
            b = b == MouseButton.Left ? MouseButton.Right : MouseButton.Left;
        return b switch
        {
            MouseButton.Left => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, 0u),
            MouseButton.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, 0u),
            MouseButton.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, 0u),
            MouseButton.X1 => (MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, XBUTTON1),
            MouseButton.X2 => (MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, XBUTTON2),
            _ => throw new ArgumentOutOfRangeException(nameof(b)),
        };
    }

    public void ButtonDown(MouseButton b)
    {
        var f = ButtonFlags(b);
        Send(MouseInput(f.down, data: f.data));
        lock (heldLock)
            heldButtons.Add(b);
    }

    public void ButtonUp(MouseButton b)
    {
        var f = ButtonFlags(b);
        Send(MouseInput(f.up, data: f.data));
        lock (heldLock)
            heldButtons.Remove(b);
    }

    public void Click(MouseButton b, int count)
    {
        int gap = Math.Min(40, (int)GetDoubleClickTime() / 5);
        for (int i = 0; i < count; i++)
        {
            ButtonDown(b);
            ButtonUp(b);
            if (i < count - 1)
                Thread.Sleep(gap);
        }
    }

    public void Wheel(int vertical, int horizontal)
    {
        // Positive vertical scrolls down (towards the user), positive horizontal scrolls right.
        if (vertical != 0)
            Send(MouseInput(MOUSEEVENTF_WHEEL, data: unchecked((uint)(-vertical * WHEEL_DELTA))));
        if (horizontal != 0)
            Send(MouseInput(MOUSEEVENTF_HWHEEL, data: unchecked((uint)(horizontal * WHEEL_DELTA))));
    }

    /// <summary>Releases every key and mouse button that mcp-ui holds down.</summary>
    public void ReleaseAll()
    {
        List<ushort> keys;
        List<MouseButton> buttons;
        lock (heldLock)
        {
            keys = heldKeys.ToList();
            buttons = heldButtons.ToList();
            heldKeys.Clear();
            heldButtons.Clear();
        }
        var inputs = new List<INPUT>();
        foreach (var b in buttons)
        {
            var f = ButtonFlags(b);
            inputs.Add(MouseInput(f.up, data: f.data));
        }
        foreach (var k in keys.AsEnumerable().Reverse())
            inputs.Add(KeyInput(k, false));
        if (inputs.Count > 0)
        {
            try { Send(inputs.ToArray()); }
            catch (McpException) { }
        }
    }
}

internal enum MouseButton
{
    Left,
    Right,
    Middle,
    X1,
    X2,
}
