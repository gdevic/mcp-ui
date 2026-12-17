using System.ComponentModel;
using McpUi.Capture;
using McpUi.Desktop;
using McpUi.Input;
using McpUi.Safety;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using static McpUi.Native.Win32;
using static McpUi.Tools.ToolSupport;

namespace McpUi.Tools;

[McpServerToolType]
internal sealed class MouseTools(SafetyController safety, InputSender input, CaptureStore captures)
{
    private const string CoordHelp = "Desktop pixels, or image pixels of capture_id.";

    private static MouseButton ParseButton(string button) => button.Trim().ToLowerInvariant() switch
    {
        "left" or "l" or "primary" => MouseButton.Left,
        "right" or "r" or "secondary" => MouseButton.Right,
        "middle" or "m" or "wheel" => MouseButton.Middle,
        "x1" or "back" => MouseButton.X1,
        "x2" or "forward" => MouseButton.X2,
        _ => throw new McpException($"Unknown mouse button \"{button}\"; use left, right, middle, x1 (back) or x2 (forward)."),
    };

    private static List<ushort> ParseModifiers(string? modifiers)
    {
        if (string.IsNullOrWhiteSpace(modifiers))
            return [];
        var combo = KeyCombo.Parse(modifiers);
        var keys = combo.AllKeys.ToList();
        if (!keys.All(KeyCombo.IsModifier))
            throw new McpException("modifiers may only contain ctrl, shift, alt and win, for example \"ctrl+shift\".");
        return keys;
    }

    private Point Target(double? x, double? y, string? captureId)
    {
        if ((x == null) != (y == null))
            throw new McpException("Give both x and y, or neither to use the current cursor position.");
        if (x == null)
            return CursorPosition;
        return captures.Resolve(captureId, x.Value, y!.Value);
    }

    private static string Where(Point p) => $"{p.X},{p.Y} on {WindowLabel(WindowManager.WindowAt(p))}";

    [McpServerTool(Name = "mouse_move", Title = "Move the mouse", Destructive = false, OpenWorld = false)]
    [Description("Moves the mouse cursor to a point, for example to show a tooltip or a hover menu.")]
    public string Move(
        [Description(CoordHelp)] double x,
        [Description(CoordHelp)] double y,
        [Description("Capture whose image coordinates x and y refer to.")] string? capture_id = null,
        [Description("Move gradually over this many milliseconds instead of jumping, for applications that react to the path.")] int duration_ms = 0,
        CancellationToken cancellationToken = default)
    {
        var p = captures.Resolve(capture_id, x, y);
        return Guarded(safety, cancellationToken, scope =>
        {
            if (duration_ms > 0)
                input.MoveSmooth(p.X, p.Y, Math.Min(duration_ms, 10000), scope.Token, scope.Checkpoint);
            else
                input.MoveTo(p.X, p.Y);
            return $"Moved the mouse to {Where(p)}.";
        });
    }

    [McpServerTool(Name = "mouse_click", Title = "Click the mouse", Destructive = true, OpenWorld = false)]
    [Description("Clicks a mouse button at a point (or at the cursor when x and y are omitted): single, double or triple click, " +
        "optionally with modifier keys held, or only presses or releases the button.")]
    public string Click(
        [Description(CoordHelp + " Omit to click at the cursor.")] double? x = null,
        [Description(CoordHelp)] double? y = null,
        [Description("Capture whose image coordinates x and y refer to.")] string? capture_id = null,
        [Description("left, right, middle, x1 (back) or x2 (forward).")] string button = "left",
        [Description("1 = click, 2 = double click, 3 = triple click.")] int count = 1,
        [Description("Modifier keys to hold during the click, such as \"ctrl\" or \"ctrl+shift\".")] string? modifiers = null,
        [Description("click, down (press and keep holding) or up (release).")] string action = "click",
        CancellationToken cancellationToken = default)
    {
        var b = ParseButton(button);
        var mods = ParseModifiers(modifiers);
        var p = Target(x, y, capture_id);
        if (count is < 1 or > 3)
            throw new McpException("count must be 1, 2 or 3.");
        string act = action.Trim().ToLowerInvariant();
        if (act is not ("click" or "down" or "up"))
            throw new McpException("action must be click, down or up.");

        return Guarded(safety, cancellationToken, scope =>
        {
            EnsureInputAllowed(WindowManager.WindowAt(p));
            input.MoveTo(p.X, p.Y);
            foreach (var m in mods)
                input.KeyDown(m);
            try
            {
                scope.Checkpoint();
                switch (act)
                {
                    case "down": input.ButtonDown(b); break;
                    case "up": input.ButtonUp(b); break;
                    default: input.Click(b, count); break;
                }
            }
            finally
            {
                for (int i = mods.Count - 1; i >= 0; i--)
                    input.KeyUp(mods[i]);
            }
            InputSender.WaitForProcessing(WindowManager.WindowAt(p), (count * 2) + (mods.Count * 2) + 1);
            string what = act switch
            {
                "down" => $"Pressed and held the {button} button",
                "up" => $"Released the {button} button",
                _ => count switch { 2 => $"Double-clicked {button}", 3 => $"Triple-clicked {button}", _ => $"Clicked {button}" },
            };
            if (mods.Count > 0)
                what += $" with {modifiers}";
            return $"{what} at {Where(p)}.";
        });
    }

    [McpServerTool(Name = "mouse_drag", Title = "Drag with the mouse", Destructive = true, OpenWorld = false)]
    [Description("Presses a mouse button at one point, moves to another and releases it: drag and drop, selecting text, drawing, moving sliders or windows.")]
    public string Drag(
        [Description(CoordHelp)] double start_x,
        [Description(CoordHelp)] double start_y,
        [Description(CoordHelp)] double end_x,
        [Description(CoordHelp)] double end_y,
        [Description("Capture whose image coordinates the points refer to.")] string? capture_id = null,
        [Description("left, right or middle.")] string button = "left",
        [Description("How long the movement takes; many applications need a gradual move to recognize a drag.")] int duration_ms = 500,
        [Description("Modifier keys to hold, such as \"ctrl\" to copy instead of move.")] string? modifiers = null,
        CancellationToken cancellationToken = default)
    {
        var b = ParseButton(button);
        var mods = ParseModifiers(modifiers);
        var from = captures.Resolve(capture_id, start_x, start_y);
        var to = captures.Resolve(capture_id, end_x, end_y);
        return Guarded(safety, cancellationToken, scope =>
        {
            EnsureInputAllowed(WindowManager.WindowAt(from));
            input.MoveTo(from.X, from.Y);
            foreach (var m in mods)
                input.KeyDown(m);
            try
            {
                input.ButtonDown(b);
                Thread.Sleep(60);
                // A small first step makes applications start the drag before the main movement.
                int nudge = from.X + (to.X > from.X ? 5 : -5);
                if (VirtualScreen.Contains(nudge, from.Y))
                    input.MoveTo(nudge, from.Y);
                input.MoveSmooth(to.X, to.Y, Math.Clamp(duration_ms, 50, 10000), scope.Token, scope.Checkpoint);
                Thread.Sleep(60);
                input.ButtonUp(b);
            }
            finally
            {
                for (int i = mods.Count - 1; i >= 0; i--)
                    input.KeyUp(mods[i]);
            }
            InputSender.WaitForProcessing(WindowManager.WindowAt(to), 8);
            return $"Dragged with the {button} button from {from.X},{from.Y} to {Where(to)}.";
        });
    }

    [McpServerTool(Name = "mouse_scroll", Title = "Scroll the mouse wheel", Destructive = false, OpenWorld = false)]
    [Description("Turns the mouse wheel over a point (or at the cursor). Windows scrolls the window under the cursor.")]
    public string Scroll(
        [Description("Wheel clicks: positive scrolls down, negative scrolls up. One click is usually three lines.")] int vertical = 0,
        [Description("Horizontal wheel clicks: positive scrolls right, negative scrolls left.")] int horizontal = 0,
        [Description(CoordHelp + " Omit to scroll at the cursor.")] double? x = null,
        [Description(CoordHelp)] double? y = null,
        [Description("Capture whose image coordinates x and y refer to.")] string? capture_id = null,
        CancellationToken cancellationToken = default)
    {
        if (vertical == 0 && horizontal == 0)
            throw new McpException("Give vertical or horizontal wheel clicks.");
        var p = Target(x, y, capture_id);
        return Guarded(safety, cancellationToken, scope =>
        {
            EnsureInputAllowed(WindowManager.WindowAt(p));
            input.MoveTo(p.X, p.Y);
            // Send the clicks one at a time, as a real wheel does; some applications ignore large deltas.
            int steps = Math.Max(Math.Abs(vertical), Math.Abs(horizontal));
            for (int i = 0; i < Math.Min(steps, 200); i++)
            {
                scope.Checkpoint();
                input.Wheel(i < Math.Abs(vertical) ? Math.Sign(vertical) : 0, i < Math.Abs(horizontal) ? Math.Sign(horizontal) : 0);
                Thread.Sleep(15);
            }
            InputSender.WaitForProcessing(WindowManager.WindowAt(p), steps);
            return $"Scrolled vertical={vertical} horizontal={horizontal} at {Where(p)}.";
        });
    }

    [McpServerTool(Name = "get_cursor_position", Title = "Get the mouse position", ReadOnly = true, OpenWorld = false)]
    [Description("Returns the mouse cursor position in desktop pixels and the window under it.")]
    public string CursorPos()
    {
        var p = CursorPosition;
        return $"Cursor at {Where(p)}.";
    }
}

[McpServerToolType]
internal sealed class KeyboardTools(SafetyController safety, InputSender input)
{
    private static IntPtr PrepareTarget(string? window, InputSender input)
    {
        IntPtr target;
        if (!string.IsNullOrWhiteSpace(window))
        {
            target = WindowManager.Resolve(window);
            EnsureInputAllowed(target);
            if (!WindowManager.Focus(target, input))
                throw new McpException($"Could not bring {WindowLabel(target)} to the foreground, so the keys were not sent.");
        }
        else
        {
            target = GetForegroundWindow();
            EnsureInputAllowed(target);
        }
        return target;
    }

    [McpServerTool(Name = "type_text", Title = "Type text", Destructive = true, OpenWorld = false)]
    [Description("Types text into the focused control as if typed on the keyboard; any character works regardless of the keyboard layout. " +
        "Newlines press Enter and tabs press Tab. Give window to focus that window first. " +
        "clear_first selects everything (ctrl+a) and deletes it before typing, which replaces the content of a text box. " +
        "method=paste puts the text on the clipboard and presses ctrl+v, which is faster for long text.")]
    public string TypeText(
        [Description("The text to type.")] string text,
        [Description("Window to focus first; default is the current foreground window.")] string? window = null,
        [Description("Select all and delete before typing.")] bool clear_first = false,
        [Description("type (key events) or paste (clipboard and ctrl+v; replaces the clipboard).")] string method = "type",
        [Description("Pause between characters in milliseconds, for applications that drop fast input.")] int delay_ms = 0,
        CancellationToken cancellationToken = default)
    {
        string m = method.Trim().ToLowerInvariant();
        if (m is not ("type" or "paste"))
            throw new McpException("method must be type or paste.");
        return Guarded(safety, cancellationToken, scope =>
        {
            var target = PrepareTarget(window, input);
            if (clear_first)
            {
                input.Tap(KeyCombo.Parse("ctrl+a"));
                input.Tap(KeyCombo.Parse("delete"));
            }
            if (m == "paste")
            {
                RunSta(() => { Clipboard.SetText(text.Length == 0 ? " " : text); return true; });
                Thread.Sleep(30);
                input.Tap(KeyCombo.Parse("ctrl+v"));
            }
            else
            {
                input.TypeText(text, Math.Clamp(delay_ms, 0, 1000), scope.Token, scope.Checkpoint);
            }
            InputSender.WaitForProcessing(GetForegroundWindow(), (m == "paste" ? 4 : text.Length * 2) + (clear_first ? 8 : 0));
            return $"{(m == "paste" ? "Pasted" : "Typed")} {text.Length} characters into {WindowLabel(target)}{(clear_first ? " after clearing it" : "")}.";
        });
    }

    [McpServerTool(Name = "press_keys", Title = "Press keys", Destructive = true, OpenWorld = false)]
    [Description("Presses key combinations, such as \"enter\", \"ctrl+s\", \"alt+f4\", \"ctrl+shift+esc\" or \"win+r\", or a sequence separated by spaces, " +
        "such as \"ctrl+a delete\" or \"down down enter\". Key names: a-z, 0-9, f1-f24, enter, esc, tab, space, backspace, delete, insert, home, end, " +
        "pageup, pagedown, up, down, left, right, ctrl, shift, alt, win, apps, printscreen, capslock, volume_up and similar, a single character " +
        "such as / or ;, \"plus\" for +, \"comma\" for a comma. action=down holds keys until action=up or release_all. " +
        "Windows does not allow programs to send ctrl+alt+delete or win+l.")]
    public string PressKeys(
        [Description("Combination or space-separated sequence of combinations.")] string keys,
        [Description("Window to focus first; default is the current foreground window.")] string? window = null,
        [Description("How many times to press the whole sequence.")] int repeat = 1,
        [Description("tap (press and release), down (press and hold), up (release held keys) or release_all.")] string action = "tap",
        [Description("How long to hold each combination when tapping, in milliseconds.")] int hold_ms = 0,
        [Description("Pause between combinations in milliseconds.")] int delay_ms = 30,
        CancellationToken cancellationToken = default)
    {
        string act = action.Trim().ToLowerInvariant();
        if (act is not ("tap" or "down" or "up" or "release_all"))
            throw new McpException("action must be tap, down, up or release_all.");
        if (act == "release_all")
        {
            var held = input.HeldKeys.Count;
            input.ReleaseAll();
            return $"Released {held} held keys and any held mouse buttons.";
        }
        var combos = KeyCombo.ParseSequence(keys);
        repeat = Math.Clamp(repeat, 1, 500);
        return Guarded(safety, cancellationToken, scope =>
        {
            var target = PrepareTarget(window, input);
            for (int r = 0; r < repeat; r++)
            {
                foreach (var c in combos)
                {
                    scope.Checkpoint();
                    switch (act)
                    {
                        case "down":
                            foreach (var k in c.AllKeys)
                                input.KeyDown(k);
                            break;
                        case "up":
                            foreach (var k in c.AllKeys.Reverse())
                                input.KeyUp(k);
                            break;
                        default:
                            input.Tap(c, Math.Clamp(hold_ms, 0, 10000));
                            break;
                    }
                    if (delay_ms > 0)
                        Thread.Sleep(Math.Min(delay_ms, 5000));
                }
            }
            InputSender.WaitForProcessing(GetForegroundWindow(), repeat * combos.Sum(c => c.AllKeys.Count() * 2));
            string verb = act switch { "down" => "Pressed and holding", "up" => "Released", _ => "Pressed" };
            string times = repeat > 1 ? $" {repeat} times" : "";
            string heldNote = act == "down" ? " Release them with action=up or release_all." : "";
            return $"{verb} {keys}{times} in {WindowLabel(target)}.{heldNote}";
        });
    }
}
