using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace McpUi.Tests;

/// <summary>A test that controls the real desktop; it runs only when MCPUI_E2E=1, because it moves the mouse and types.</summary>
public sealed class DesktopFactAttribute : FactAttribute
{
    public DesktopFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("MCPUI_E2E") != "1")
            Skip = "Controls the desktop; set MCPUI_E2E=1 to run it.";
    }
}

public class NotepadEndToEndTests
{
    private static string ServerPath() => TestServer.Path;

    private static async Task<string> Call(McpClient client, string tool, Dictionary<string, object?> args, bool expectError = false)
    {
        var result = await client.CallToolAsync(tool, args);
        string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        Assert.True((result.IsError == true) == expectError, $"{tool}: {text}");
        return text;
    }

    private static string FirstId(string text, string prefix) => Regex.Match(text, $@"\b({prefix}\d+)\b").Groups[1].Value;

    [DesktopFact]
    public async Task DrivesNotepadThroughMcp()
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions { Command = ServerPath(), Arguments = ["--stdio"], Name = "mcp-ui" });
        await using var client = await McpClient.CreateAsync(transport);

        var tools = await client.ListToolsAsync();
        Assert.Contains(tools, t => t.Name == "screenshot");
        Assert.Contains(tools, t => t.Name == "type_text");

        string launched = await Call(client, "launch_app", new() { ["target"] = "notepad" });
        string handle = Regex.Match(launched, @"0x[0-9A-F]+").Value;
        Assert.False(string.IsNullOrEmpty(handle), launched);
        try
        {
            await Call(client, "move_resize_window", new() { ["window"] = handle, ["x"] = 150, ["y"] = 120, ["width"] = 1000, ["height"] = 600 });
            string listed = await Call(client, "list_windows", new() { ["filter"] = "notepad" });
            Assert.Contains("bounds=150,120,1000x600", listed);

            const string text = "mcp-ui end-to-end ü ✓\nsecond line";
            await Call(client, "type_text", new() { ["window"] = handle, ["text"] = text });

            // Read back through UI Automation.
            string found = await Call(client, "ui_find", new() { ["window"] = handle, ["control_type"] = "Document" });
            string id = FirstId(found, "e");
            string content = await Call(client, "ui_action", new() { ["element_id"] = id, ["action"] = "get_text" });
            Assert.Equal(text.Replace("\n", "\r\n"), content);

            // Read back through OCR.
            string ocr = await Call(client, "read_text", new() { ["window"] = handle, ["find"] = "end-to-end" });
            Assert.Contains("mcp-ui end-to-end", ocr);

            // Delete everything with keys and check that the text is gone.
            await Call(client, "press_keys", new() { ["window"] = handle, ["keys"] = "ctrl+a delete" });
            Assert.Equal("", await Call(client, "ui_action", new() { ["element_id"] = id, ["action"] = "get_text" }));

            // Replace the text with clear_first, then click into it using screenshot coordinates.
            await Call(client, "type_text", new() { ["window"] = handle, ["text"] = "first" });
            await Call(client, "type_text", new() { ["window"] = handle, ["text"] = "replaced", ["clear_first"] = true });
            Assert.Equal("replaced", await Call(client, "ui_action", new() { ["element_id"] = id, ["action"] = "get_text" }));

            var shot = await client.CallToolAsync("screenshot", new Dictionary<string, object?> { ["window"] = handle, ["max_size"] = 500 });
            Assert.NotEqual(true, shot.IsError);
            var image = Assert.Single(shot.Content.OfType<ImageContentBlock>());
            Assert.Equal("image/png", image.MimeType);
            string info = shot.Content.OfType<TextContentBlock>().Single().Text;
            string capture = FirstId(info, "c");
            Assert.Contains("image=500x300", info);
            await Call(client, "mouse_click", new() { ["x"] = 400, ["y"] = 200, ["capture_id"] = capture });
            string focused = await Call(client, "get_focused_element", new());
            Assert.Contains("Text Editor", focused);

            // Close without saving: the save dialog appears and its button is pressed through UI Automation.
            await Call(client, "close_window", new() { ["window"] = handle, ["wait_ms"] = 1000 });
            string dontSave = await Call(client, "ui_find", new() { ["window"] = "Notepad", ["name"] = "Don't Save", ["control_type"] = "Button" });
            await Call(client, "ui_action", new() { ["element_id"] = FirstId(dontSave, "e"), ["action"] = "invoke" });
            string gone = await Call(client, "wait_for", new() { ["condition"] = "window_gone", ["window"] = handle, ["timeout_ms"] = 5000 });
            Assert.DoesNotContain("Timed out", gone);
        }
        finally
        {
            // If anything failed, end the Notepad this test started.
            var pid = Regex.Match(launched, @"\(pid (\d+)\)");
            if (pid.Success)
            {
                try { System.Diagnostics.Process.GetProcessById(int.Parse(pid.Groups[1].Value)).Kill(); }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
        }
    }

    [DesktopFact]
    public async Task InjectedHotkeyDoesNotToggleTheEmergencyStop()
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions { Command = ServerPath(), Arguments = ["--stdio"], Name = "mcp-ui" });
        await using var client = await McpClient.CreateAsync(transport);
        string launched = await Call(client, "launch_app", new() { ["target"] = "notepad" });
        string handle = Regex.Match(launched, @"0x[0-9A-F]+").Value;
        try
        {
            await Call(client, "press_keys", new() { ["window"] = handle, ["keys"] = "ctrl+alt+f12" });
            Assert.Contains("emergency stop: off", await Call(client, "status", new()));
        }
        finally
        {
            await Call(client, "kill_process", new() { ["pid"] = int.Parse(Regex.Match(launched, @"\(pid (\d+)\)").Groups[1].Value) });
        }
    }

    [DesktopFact]
    public async Task StopEventBlocksActionsUntilReset()
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions { Command = ServerPath(), Arguments = ["--stdio"], Name = "mcp-ui" });
        await using var client = await McpClient.CreateAsync(transport);
        await Call(client, "status", new());
        using var stop = EventWaitHandle.OpenExisting(@"Local\McpUi.EmergencyStop");
        stop.Set();
        try
        {
            string blocked = await Call(client, "mouse_move", new() { ["x"] = 10, ["y"] = 10 }, expectError: true);
            Assert.Contains("Stopped by the user", blocked);
            // Reading the screen is still allowed.
            await Call(client, "list_windows", new());
        }
        finally
        {
            stop.Reset();
        }
        await Call(client, "get_cursor_position", new());
        Assert.Contains("emergency stop: off", await Call(client, "status", new()));
    }
}
