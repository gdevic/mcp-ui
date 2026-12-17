using McpUi.Input;
using ModelContextProtocol;
using Xunit;

namespace McpUi.Tests;

public class KeyComboTests
{
    // A fixed US-layout mapper, so the results do not depend on the keyboard layout of the test machine.
    private static bool UsLayout(char c, out ushort vk, out bool shift, out bool ctrl, out bool alt)
    {
        ctrl = alt = false;
        (vk, shift) = c switch
        {
            '/' => ((ushort)0xBF, false),
            '?' => ((ushort)0xBF, true),
            '+' => ((ushort)0xBB, true),
            ';' => ((ushort)0xBA, false),
            _ => ((ushort)0, false),
        };
        return vk != 0;
    }

    private static KeyCombo Parse(string s) => KeyCombo.Parse(s, UsLayout);

    [Theory]
    [InlineData("ctrl+shift+s", new ushort[] { 0x11, 0x10 }, 0x53)]
    [InlineData("alt+f4", new ushort[] { 0x12 }, 0x73)]
    [InlineData("Ctrl+Alt+F12", new ushort[] { 0x11, 0x12 }, 0x7B)]
    [InlineData("enter", new ushort[] { }, 0x0D)]
    [InlineData("win", new ushort[] { }, 0x5B)]
    [InlineData("win+r", new ushort[] { 0x5B }, 0x52)]
    [InlineData("ctrl+shift", new ushort[] { 0x11 }, 0x10)]
    [InlineData("shift+tab", new ushort[] { 0x10 }, 0x09)]
    [InlineData("ctrl+plus", new ushort[] { 0x11 }, 0xBB)]
    [InlineData("ctrl+/", new ushort[] { 0x11 }, 0xBF)]
    [InlineData("ctrl+?", new ushort[] { 0x11, 0x10 }, 0xBF)]
    [InlineData("ctrl++", new ushort[] { 0x11, 0x10 }, 0xBB)]
    [InlineData("+", new ushort[] { 0x10 }, 0xBB)]
    [InlineData("vk0x41", new ushort[] { }, 0x41)]
    [InlineData("A", new ushort[] { }, 0x41)]
    [InlineData("numpad5", new ushort[] { }, 0x65)]
    [InlineData("pagedown", new ushort[] { }, 0x22)]
    public void ParsesCombinationsToGoldenValues(string text, ushort[] modifiers, int key)
    {
        var combo = Parse(text);
        Assert.Equal(modifiers, combo.Modifiers);
        Assert.Equal((ushort)key, combo.Key);
    }

    [Fact]
    public void ParsesSequences()
    {
        var seq = KeyCombo.ParseSequence("ctrl+a delete, down  enter", UsLayout);
        Assert.Equal(4, seq.Count);
        Assert.Equal((ushort)0x41, seq[0].Key);
        Assert.Equal(new ushort[] { 0x11 }, seq[0].Modifiers);
        Assert.Equal((ushort)0x2E, seq[1].Key);
        Assert.Equal((ushort)0x28, seq[2].Key);
        Assert.Equal((ushort)0x0D, seq[3].Key);
    }

    [Theory]
    [InlineData("a+ctrl")]
    [InlineData("ctrl+")]
    [InlineData("ctrl+nosuchkey")]
    [InlineData("")]
    [InlineData("ctrl+§")]
    public void RejectsInvalidCombinations(string text)
    {
        Assert.Throws<McpException>(() => Parse(text));
    }

    [Theory]
    [InlineData(0x25, true)]
    [InlineData(0x2E, true)]
    [InlineData(0xA5, true)]
    [InlineData(0x41, false)]
    [InlineData(0x0D, false)]
    [InlineData(0x60, false)]
    public void MarksExtendedKeys(int vk, bool extended)
    {
        Assert.Equal(extended, KeyCombo.IsExtended((ushort)vk));
    }
}
