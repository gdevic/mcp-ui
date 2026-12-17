using System.Diagnostics;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace McpUi.Tests;

internal static class TestServer
{
    /// <summary>The mcp-ui.exe that the build copies next to the test assembly.</summary>
    public static string Path
    {
        get
        {
            string local = System.IO.Path.Combine(AppContext.BaseDirectory, "mcp-ui.exe");
            if (File.Exists(local))
                return local;
            throw new FileNotFoundException("mcp-ui.exe is not next to the test assembly; build the solution first.", local);
        }
    }

    public static (int exitCode, string output) RunCommand(params string[] args)
    {
        var psi = new ProcessStartInfo(Path) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(30_000), "mcp-ui did not exit");
        return (p.ExitCode, output);
    }
}

// These tests start the server but do not touch the desktop, so they run everywhere, on GitHub too.
public class ServerTests
{
    [Fact]
    public async Task AnswersOverStdio()
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions { Command = TestServer.Path, Arguments = ["--stdio", "--no-tray"], Name = "mcp-ui" });
        await using var client = await McpClient.CreateAsync(transport);
        Assert.Equal("mcp-ui", client.ServerInfo?.Name);

        var names = (await client.ListToolsAsync()).Select(t => t.Name).ToHashSet();
        foreach (string expected in new[] { "screenshot", "read_text", "mouse_click", "type_text", "press_keys", "ui_tree", "ui_action", "launch_app", "wait_for", "status" })
            Assert.Contains(expected, names);

        var status = await client.CallToolAsync("status", new Dictionary<string, object?>());
        Assert.NotEqual(true, status.IsError);
        string text = string.Join("\n", status.Content.OfType<TextContentBlock>().Select(t => t.Text));
        Assert.Contains("mcp-ui", text);
        Assert.Contains("emergency stop", text);
    }

    [Fact]
    public void VersionMatchesTheVersionFile()
    {
        string file = File.ReadAllText(System.IO.Path.Combine(RepositoryRoot(), "VERSION")).Trim();
        var (code, output) = TestServer.RunCommand("--version");
        Assert.Equal(0, code);
        Assert.Equal(file, output.Trim());
    }

    [Fact]
    public void HelpPrintsTheCommands()
    {
        var (code, output) = TestServer.RunCommand("help");
        Assert.Equal(0, code);
        Assert.Contains("mcp-ui setup", output);
        Assert.Contains("--stdio", output);
    }

    [Theory]
    [InlineData("nosuchcommand")]
    [InlineData("--nosuchoption")]
    public void RejectsUnknownArguments(string arg)
    {
        var (code, output) = TestServer.RunCommand(arg);
        Assert.NotEqual(0, code);
        Assert.Contains("nosuch", output);
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "mcp-ui.sln")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("The repository root (with mcp-ui.sln) is not above the test assembly.");
    }
}
