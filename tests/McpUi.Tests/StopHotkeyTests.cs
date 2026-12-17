using McpUi.Input;
using McpUi.Safety;
using Xunit;
using M = McpUi.Safety.StopHotkey.Mods;

namespace McpUi.Tests;

public class StopHotkeyTests
{
    private static readonly KeyCombo ShiftEsc = KeyCombo.Parse("shift+esc");

    [Theory]
    [InlineData(0x1B, (int)M.Shift, true)]
    // Ctrl+Shift+Esc opens Task Manager and must reach Windows.
    [InlineData(0x1B, (int)(M.Ctrl | M.Shift), false)]
    [InlineData(0x1B, (int)(M.Shift | M.Alt), false)]
    [InlineData(0x1B, (int)(M.Shift | M.Win), false)]
    // Esc alone closes dialogs and menus as usual.
    [InlineData(0x1B, (int)M.None, false)]
    // Ctrl+Esc opens the Start menu as usual.
    [InlineData(0x1B, (int)M.Ctrl, false)]
    [InlineData(0x41, (int)M.Shift, false)]
    public void ShiftEscMatchesOnlyWithExactlyShift(int vk, int held, bool expected)
    {
        Assert.Equal(expected, StopHotkey.Matches(ShiftEsc, (uint)vk, (M)held));
    }

    [Theory]
    [InlineData("shift+esc", (int)M.Shift)]
    [InlineData("ctrl+alt+f12", (int)(M.Ctrl | M.Alt))]
    [InlineData("rctrl+lshift+pause", (int)(M.Ctrl | M.Shift))]
    [InlineData("win+esc", (int)M.Win)]
    [InlineData("esc", (int)M.None)]
    public void RequiredModifiersMatchGoldenValues(string hotkey, int expected)
    {
        Assert.Equal((M)expected, StopHotkey.Required(KeyCombo.Parse(hotkey)));
    }

    [Fact]
    public void HotkeyIdsDifferForDifferentKeys()
    {
        Assert.Equal("2-1B", StopHotkey.Id(ShiftEsc));
        Assert.Equal("5-7B", StopHotkey.Id(KeyCombo.Parse("ctrl+alt+f12")));
        Assert.Equal(StopHotkey.Id(KeyCombo.Parse("lshift+esc")), StopHotkey.Id(ShiftEsc));
    }
}
