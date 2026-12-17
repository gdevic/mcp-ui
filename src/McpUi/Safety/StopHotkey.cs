using McpUi.Input;

namespace McpUi.Safety;

// Decides whether a physical key press is the emergency stop hotkey. The modifiers held must be exactly
// those of the hotkey, so that Shift+Esc does not also catch Ctrl+Shift+Esc, which opens Task Manager.
internal static class StopHotkey
{
    [Flags]
    public enum Mods
    {
        None = 0,
        Ctrl = 1,
        Shift = 2,
        Alt = 4,
        Win = 8,
    }

    public static Mods ModsOf(ushort vk) => vk switch
    {
        0x11 or 0xA2 or 0xA3 => Mods.Ctrl,
        0x10 or 0xA0 or 0xA1 => Mods.Shift,
        0x12 or 0xA4 or 0xA5 => Mods.Alt,
        0x5B or 0x5C => Mods.Win,
        _ => Mods.None,
    };

    public static Mods Required(KeyCombo hotkey) => hotkey.Modifiers.Aggregate(Mods.None, (m, vk) => m | ModsOf(vk));

    public static bool Matches(KeyCombo hotkey, uint vk, Mods held) => vk == hotkey.Key && held == Required(hotkey);

    /// <summary>A name for the hotkey that is the same in every process, for the mutex that picks its owner.</summary>
    public static string Id(KeyCombo hotkey) => $"{(int)Required(hotkey):X}-{hotkey.Key:X2}";
}
