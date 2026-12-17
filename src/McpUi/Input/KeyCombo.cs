using McpUi.Native;
using ModelContextProtocol;

namespace McpUi.Input;

// One key combination, such as ctrl+shift+s: modifiers are pressed in order, then the key,
// then everything is released in reverse order. Key is 0 for a combination of modifiers only.
internal sealed record KeyCombo(IReadOnlyList<ushort> Modifiers, ushort Key, string Text)
{
    public const ushort VK_SHIFT = 0x10;
    public const ushort VK_CONTROL = 0x11;
    public const ushort VK_MENU = 0x12;
    public const ushort VK_LWIN = 0x5B;

    private static readonly Dictionary<string, ushort> ModifierNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = VK_CONTROL, ["control"] = VK_CONTROL,
        ["shift"] = VK_SHIFT,
        ["alt"] = VK_MENU, ["menu"] = VK_MENU,
        ["win"] = VK_LWIN, ["windows"] = VK_LWIN, ["meta"] = VK_LWIN, ["super"] = VK_LWIN, ["cmd"] = VK_LWIN,
        ["lctrl"] = 0xA2, ["rctrl"] = 0xA3,
        ["lshift"] = 0xA0, ["rshift"] = 0xA1,
        ["lalt"] = 0xA4, ["ralt"] = 0xA5, ["altgr"] = 0xA5,
        ["lwin"] = VK_LWIN, ["rwin"] = 0x5C,
    };

    // Named keys. Punctuation names refer to the key positions of the US layout.
    private static readonly Dictionary<string, ushort> KeyNames = BuildKeyNames();

    private static Dictionary<string, ushort> BuildKeyNames()
    {
        var d = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["enter"] = 0x0D, ["return"] = 0x0D,
            ["esc"] = 0x1B, ["escape"] = 0x1B,
            ["tab"] = 0x09,
            ["space"] = 0x20, ["spacebar"] = 0x20,
            ["backspace"] = 0x08, ["bksp"] = 0x08, ["back"] = 0x08,
            ["delete"] = 0x2E, ["del"] = 0x2E,
            ["insert"] = 0x2D, ["ins"] = 0x2D,
            ["home"] = 0x24, ["end"] = 0x23,
            ["pageup"] = 0x21, ["pgup"] = 0x21, ["prior"] = 0x21,
            ["pagedown"] = 0x22, ["pgdn"] = 0x22, ["next"] = 0x22,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
            ["capslock"] = 0x14, ["numlock"] = 0x90, ["scrolllock"] = 0x91,
            ["printscreen"] = 0x2C, ["prtsc"] = 0x2C, ["prtscr"] = 0x2C, ["snapshot"] = 0x2C,
            ["pause"] = 0x13, ["break"] = 0x13,
            ["apps"] = 0x5D, ["contextmenu"] = 0x5D,
            ["sleep"] = 0x5F,
            ["multiply"] = 0x6A, ["add"] = 0x6B, ["separator"] = 0x6C, ["subtract"] = 0x6D, ["decimal"] = 0x6E, ["divide"] = 0x6F,
            ["browser_back"] = 0xA6, ["browser_forward"] = 0xA7, ["browser_refresh"] = 0xA8, ["browser_stop"] = 0xA9,
            ["browser_search"] = 0xAA, ["browser_favorites"] = 0xAB, ["browser_home"] = 0xAC,
            ["volume_mute"] = 0xAD, ["volume_down"] = 0xAE, ["volume_up"] = 0xAF,
            ["media_next"] = 0xB0, ["media_prev"] = 0xB1, ["media_stop"] = 0xB2, ["media_play_pause"] = 0xB3,
            ["semicolon"] = 0xBA, ["equals"] = 0xBB, ["plus"] = 0xBB, ["comma"] = 0xBC, ["minus"] = 0xBD,
            ["period"] = 0xBE, ["dot"] = 0xBE, ["slash"] = 0xBF, ["backtick"] = 0xC0, ["grave"] = 0xC0,
            ["lbracket"] = 0xDB, ["backslash"] = 0xDC, ["rbracket"] = 0xDD, ["quote"] = 0xDE, ["apostrophe"] = 0xDE,
        };
        for (int i = 1; i <= 24; i++)
            d["f" + i] = (ushort)(0x70 + i - 1);
        for (int i = 0; i <= 9; i++)
            d["numpad" + i] = (ushort)(0x60 + i);
        return d;
    }

    // Keys that need KEYEVENTF_EXTENDEDKEY, so that, for example, an arrow key is not read as a numpad key.
    private static readonly HashSet<ushort> ExtendedKeys =
    [
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2C, 0x2D, 0x2E,
        0x5B, 0x5C, 0x5D, 0x6F, 0x90, 0xA3, 0xA5, 0x03,
        0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xAB, 0xAC, 0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7,
    ];

    public static bool IsExtended(ushort vk) => ExtendedKeys.Contains(vk);

    public static bool IsModifier(ushort vk) => vk is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LWIN or 0x5C or (>= 0xA0 and <= 0xA5);

    // Maps a single character to a virtual key and the modifiers it needs on the current layout.
    // Returns false when the layout has no key for the character.
    public delegate bool CharMapper(char c, out ushort vk, out bool shift, out bool ctrl, out bool alt);

    public static bool MapCharWithForegroundLayout(char c, out ushort vk, out bool shift, out bool ctrl, out bool alt)
    {
        uint thread = Win32.GetWindowThreadProcessId(Win32.GetForegroundWindow(), out _);
        IntPtr layout = Win32.GetKeyboardLayout(thread);
        short r = Win32.VkKeyScanExW(c, layout);
        vk = 0; shift = ctrl = alt = false;
        if (r == -1)
            return false;
        vk = (ushort)(r & 0xFF);
        int state = (r >> 8) & 0xFF;
        shift = (state & 1) != 0;
        ctrl = (state & 2) != 0;
        alt = (state & 4) != 0;
        return true;
    }

    /// <summary>Parses one combination such as "ctrl+shift+s", "alt+f4", "win" or "ctrl+/".</summary>
    public static KeyCombo Parse(string text, CharMapper? mapChar = null)
    {
        mapChar ??= MapCharWithForegroundLayout;
        string s = text.Trim();
        if (s.Length == 0)
            throw new McpException("Empty key combination.");

        var parts = s.Split('+');
        // "ctrl++" means ctrl and the plus character; a lone "+" means the plus character.
        if (s.EndsWith("++", StringComparison.Ordinal) || s == "+")
        {
            parts = s[..^1].TrimEnd('+').Split('+', StringSplitOptions.RemoveEmptyEntries).Append("+").ToArray();
        }

        var modifiers = new List<ushort>();
        ushort key = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i].Trim();
            if (p.Length == 0)
                throw new McpException($"Invalid key combination \"{text}\": empty part. Use \"plus\" for the + key.");
            bool isModifier = ModifierNames.TryGetValue(p, out var mod);

            if (i < parts.Length - 1)
            {
                if (!isModifier)
                    throw new McpException($"Invalid key combination \"{text}\": \"{p}\" is not a modifier. Modifiers are ctrl, shift, alt and win, and the key comes last.");
                if (!modifiers.Contains(mod))
                    modifiers.Add(mod);
            }
            else
            {
                // A modifier in the last place is the key itself, as in "win" or "ctrl+shift".
                key = isModifier ? mod : ResolveKey(p, text, modifiers, mapChar);
            }
        }

        return new KeyCombo(modifiers, key, s);
    }

    private static ushort ResolveKey(string p, string text, List<ushort> modifiers, CharMapper mapChar)
    {
        if (KeyNames.TryGetValue(p, out var vk))
            return vk;
        if (p.Length == 1)
        {
            char c = p[0];
            if (c is >= 'a' and <= 'z')
                return (ushort)(c - 'a' + 0x41);
            if (c is >= 'A' and <= 'Z')
                return (ushort)(c - 'A' + 0x41);
            if (c is >= '0' and <= '9')
                return (ushort)(c - '0' + 0x30);
            if (mapChar(c, out vk, out bool shift, out bool ctrl, out bool alt))
            {
                if (shift && !modifiers.Contains(VK_SHIFT))
                    modifiers.Add(VK_SHIFT);
                if (ctrl && !modifiers.Contains(VK_CONTROL))
                    modifiers.Add(VK_CONTROL);
                if (alt && !modifiers.Contains(VK_MENU))
                    modifiers.Add(VK_MENU);
                return vk;
            }
            throw new McpException($"The current keyboard layout has no key for \"{c}\". Use type_text to enter it.");
        }
        if (p.StartsWith("vk", StringComparison.OrdinalIgnoreCase) && p.Length > 2)
        {
            string num = p[2..];
            bool ok = num.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? ushort.TryParse(num[2..], System.Globalization.NumberStyles.HexNumber, null, out vk)
                : ushort.TryParse(num, out vk);
            if (ok && vk is > 0 and < 0xFF)
                return vk;
        }
        throw new McpException($"Unknown key \"{p}\" in \"{text}\". Use names such as enter, esc, tab, space, backspace, delete, home, end, pageup, pagedown, up, down, left, right, f1-f24, a-z, 0-9, a single character, or vk0x41 for a virtual-key code.");
    }

    /// <summary>Parses a sequence of combinations separated by spaces or commas, such as "ctrl+a delete".</summary>
    public static IReadOnlyList<KeyCombo> ParseSequence(string text, CharMapper? mapChar = null)
    {
        var items = text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (items.Length == 0)
            throw new McpException("No keys given.");
        return items.Select(i => Parse(i, mapChar)).ToList();
    }

    public IEnumerable<ushort> AllKeys => Key == 0 ? Modifiers : Modifiers.Append(Key);
}
