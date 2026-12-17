using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using McpUi.Desktop;
using McpUi.Safety;

namespace McpUi;

// The commands a person runs in a terminal: setup adds this copy of mcp-ui to Claude Code by its own
// path, so the program works from wherever it is unpacked or built; status says what is set up and
// running; remove undoes setup.
internal static class Commands
{
    public const string ServerName = "mcp-ui";

    private static string Self => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "mcp-ui.exe");

    private static void Say(string line) => Console.Out.WriteLine(line);

    public static int Run(string command, int argCount)
    {
        string c = command.ToLowerInvariant();
        if ((c is "setup" or "status" or "remove") && argCount > 1)
        {
            Say($"{c} takes no arguments.");
            return 1;
        }
        switch (c)
        {
            case "setup": return Setup();
            case "status": return Status();
            case "remove": return Remove();
            case "help": Console.Out.Write(Program.Usage); return 0;
            default:
                Say($"Unknown command \"{command}\".");
                Say("");
                Console.Out.Write(Program.Usage);
                return 1;
        }
    }

    private static int Setup()
    {
        string self = Self;
        var claude = ClaudeCli.Find();
        if (claude == null)
        {
            Say($"Claude Code was not found. To another assistant, give the MCP server by its command \"{self}\" with the one argument \"--stdio\".");
            return 1;
        }
        claude.Run("mcp", "remove", ServerName, "-s", "user");
        var added = claude.Run("mcp", "add", "--scope", "user", ServerName, "--", self, "--stdio");
        if (!added.Ok)
        {
            Say($"Claude Code did not take the server:\n{added.Output}");
            return 1;
        }
        Say($"Claude Code has the server, as \"{ServerName}\", from {self}.");
        Say("A Claude Code session started from now on can use it; a session already running gets it with /mcp.");
        if (InBuildFolder(self))
            Say("This copy is in a build folder, which the next build replaces. A copy from a release, or one made with dotnet publish, stays as it is.");
        return 0;
    }

    private static int Status()
    {
        string self = Self;
        Say($"mcp-ui {AppInfo.Version}, run from {self}");
        var os = Environment.OSVersion.Version;
        Say($"Windows {os} ({(os.Build >= 22000 ? "Windows 11" : "Windows 10")}), integrity level {Elevation.LevelName(Elevation.OwnLevel)}");

        var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(self))
            .Concat(Process.GetProcessesByName(ServerName))
            .Where(p => p.Id != Environment.ProcessId)
            .GroupBy(p => p.Id).Select(g => g.First())
            .ToList();
        if (running.Count == 0)
            Say("Running: none.");
        foreach (var p in running)
            Say($"Running: pid {p.Id}, {Elevation.ProcessPath((uint)p.Id) ?? "(path not readable)"}");

        bool stopped = false;
        if (EventWaitHandle.TryOpenExisting(SafetyController.StopEventName, out var stop))
        {
            using (stop)
                stopped = stop.WaitOne(0);
        }
        Say(stopped ? "Emergency stop: on. Actions that change the desktop are blocked until you resume them from the tray icon's menu." : "Emergency stop: off.");
        Say(File.Exists(HttpToken.FilePath) ? $"HTTP token: saved in {HttpToken.FilePath}" : "HTTP token: none yet; the HTTP server makes one.");

        var claude = ClaudeCli.Find();
        if (claude == null)
        {
            Say("Claude Code: not found.");
            return 1;
        }
        var got = claude.Run("mcp", "get", ServerName);
        if (!got.Ok)
        {
            Say("Claude Code: does not have the server. Run: mcp-ui setup");
            return 1;
        }
        var m = Regex.Match(got.Output, @"^\s*Command:\s*(.+?)\s*$", RegexOptions.Multiline);
        string? command = m.Success ? m.Groups[1].Value.Trim('"') : null;
        if (command != null && SamePath(command, self))
        {
            Say("Claude Code: has the server, from this copy.");
            return 0;
        }
        Say($"Claude Code: has the server from {command ?? "another place"}, not from this copy. To use this copy, run: mcp-ui setup");
        return 1;
    }

    private static int Remove()
    {
        var claude = ClaudeCli.Find();
        if (claude == null)
            Say("Claude Code: not found.");
        else
            Say(claude.Run("mcp", "remove", ServerName, "-s", "user").Ok ? "Taken out of Claude Code." : "Claude Code did not have the server.");
        bool had = File.Exists(HttpToken.FilePath);
        if (had)
            File.Delete(HttpToken.FilePath);
        Say(had ? "The HTTP token is deleted." : "No HTTP token was saved.");
        return 0;
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool InBuildFolder(string path) =>
        path.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase);
}

// Claude Code's own command line, which keeps its list of MCP servers.
internal sealed class ClaudeCli(string path)
{
    public static ClaudeCli? Find()
    {
        string[] dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string dir in dirs)
        {
            // The native installer gives claude.exe; an npm install gives claude.cmd.
            foreach (string ext in new[] { ".exe", ".cmd", ".bat" })
            {
                string candidate;
                try { candidate = Path.Combine(dir.Trim('"'), "claude" + ext); }
                catch (ArgumentException) { continue; }
                if (File.Exists(candidate))
                    return new ClaudeCli(candidate);
            }
        }
        return null;
    }

    public (bool Ok, string Output) Run(params string[] args)
    {
        ProcessStartInfo psi;
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            psi = new ProcessStartInfo(path);
            foreach (string a in args)
                psi.ArgumentList.Add(a);
        }
        else
        {
            // cmd /s removes only the outer pair of quotes, so the quotes around each argument stay.
            string line = string.Join(" ", new[] { path }.Concat(args).Select(Quote));
            psi = new ProcessStartInfo("cmd.exe") { Arguments = $"/d /s /c \"{line}\"" };
        }
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;

        Process p;
        try
        {
            p = Process.Start(psi) ?? throw new Win32Exception("no process");
        }
        catch (Win32Exception e)
        {
            return (false, $"Could not run {path}: {e.Message}");
        }
        using (p)
        {
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(120_000))
            {
                try { p.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                return (false, "Claude Code did not answer within two minutes.");
            }
            return (p.ExitCode == 0, (stdout.Result + stderr.Result).Trim());
        }
    }

    private static string Quote(string a) =>
        a.Length > 0 && a.IndexOfAny([' ', '\t', '"', '&', '|', '<', '>', '^', '%', '(', ')']) < 0 ? a : "\"" + a.Replace("\"", "\"\"") + "\"";
}
