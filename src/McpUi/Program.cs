using System.Net;
using System.Security.Cryptography;
using System.Text;
using McpUi.Automation;
using McpUi.Capture;
using McpUi.Input;
using McpUi.Native;
using McpUi.Safety;
using McpUi.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace McpUi;

internal sealed record Options(
    string? Mode,
    int Port,
    string StopHotkey,
    bool Tray,
    bool PrintToken,
    bool PrintVersion,
    bool Help);

internal static class Program
{
    public const int DefaultPort = 8765;

    public const string Usage = """
        mcp-ui: lets an AI assistant on this computer use the Windows desktop, over MCP.

          mcp-ui setup     Adds this copy of mcp-ui to Claude Code for all your projects, by its path.
                           Run it again after you move the folder.
          mcp-ui status    What is set up and what is running.
          mcp-ui remove    Takes mcp-ui out of Claude Code and deletes its HTTP token.

          mcp-ui --stdio               The MCP server over stdin and stdout, as an assistant starts it.
          mcp-ui --http [--port N]     The MCP server over HTTP at http://127.0.0.1:N/mcp (port 8765 by
                                       default), for clients that connect by URL with the token below.
          --stop-hotkey KEYS           The emergency stop hotkey, ctrl+alt+f12 by default.
          --no-tray                    No tray icon; the hotkey still works.
          --print-token                Writes the HTTP token and exits.
          --version                    Writes the version and exits.

        Started by a double click, mcp-ui runs the HTTP server with its icon in the tray.

        """;

    [STAThread]
    private static int Main(string[] args)
    {
        // A first word without a dash is a command that a person runs in a terminal.
        if (args.Length > 0 && !args[0].StartsWith('-') && args[0] != "/?")
            return Commands.Run(args[0], args.Length);

        Options opts;
        try
        {
            opts = ParseArgs(args);
        }
        catch (ArgumentException e)
        {
            ShowMessage(e.Message + "\n\n" + Usage, error: true);
            return 2;
        }
        if (opts.Help)
        {
            Console.Out.Write(Usage);
            return 0;
        }
        if (opts.PrintVersion)
        {
            Console.Out.WriteLine(AppInfo.Version);
            return 0;
        }
        if (opts.PrintToken)
        {
            Console.Out.WriteLine(HttpToken.LoadOrCreate());
            return 0;
        }

        // An assistant starts the server with its input redirected. A double click gives the process a
        // console of its own; typed in a terminal with no option, mcp-ui only says how to use it.
        string? mode = opts.Mode ?? (Console.IsInputRedirected ? "stdio" : ConsoleWindow.OwnedByThisProcess ? "http" : null);
        if (mode == null)
        {
            Console.Out.Write(Usage);
            return 0;
        }
        if (ConsoleWindow.OwnedByThisProcess)
            ConsoleWindow.Hide();
        // The client ends a stdio server by closing its input. Ctrl+C pressed in a console that the
        // server shares with its client is meant for the client.
        if (mode == "stdio")
            Win32.SetConsoleCtrlHandler(IntPtr.Zero, true);

        KeyCombo hotkey;
        try
        {
            hotkey = KeyCombo.Parse(opts.StopHotkey, (char c, out ushort vk, out bool s, out bool ct, out bool a) => { vk = 0; s = ct = a = false; return false; });
        }
        catch (ModelContextProtocol.McpException e)
        {
            ShowMessage($"Invalid --stop-hotkey: {e.Message}", error: true);
            return 2;
        }

        var input = new InputSender();
        using var safety = new SafetyController(input, hotkey);
        var copyItems = mode == "http"
            ? new List<(string, Func<string>)>
            {
                ("Copy server URL", () => $"http://127.0.0.1:{opts.Port}/mcp"),
                ("Copy access token", HttpToken.LoadOrCreate),
            }
            : [];
        string modeText = mode == "http" ? $"HTTP port {opts.Port}" : $"stdio, pid {Environment.ProcessId}";
        using var tray = new TrayIcon(safety, modeText, copyItems, opts.Tray);
        tray.Start();

        try
        {
            if (mode == "http")
                RunHttp(opts, input, safety, tray);
            else
                RunStdio(input, safety, tray);
            return 0;
        }
        catch (Exception e) when (mode == "http" && e is IOException or Microsoft.AspNetCore.Connections.AddressInUseException)
        {
            ShowMessage($"mcp-ui could not listen on port {opts.Port}: {e.Message}\nAnother mcp-ui may already be running; use --port to pick another port.", error: true);
            return 1;
        }
        finally
        {
            input.ReleaseAll();
        }
    }

    private static Options ParseArgs(string[] args)
    {
        string? mode = null;
        int port = DefaultPort;
        string hotkey = "ctrl+alt+f12";
        bool tray = true, printToken = false, printVersion = false, help = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].ToLowerInvariant();
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value.");
            switch (a)
            {
                case "--stdio": mode = "stdio"; break;
                case "--http": mode = "http"; break;
                case "--port":
                    if (!int.TryParse(Next(), out port) || port is < 1 or > 65535)
                        throw new ArgumentException("--port needs a number from 1 to 65535.");
                    break;
                case "--stop-hotkey": hotkey = Next(); break;
                case "--no-tray": tray = false; break;
                case "--print-token": printToken = true; break;
                case "--version": printVersion = true; break;
                case "--help": case "-h": case "/?": help = true; break;
                default: throw new ArgumentException($"Unknown argument \"{args[i]}\".");
            }
        }
        return new Options(mode, port, hotkey, tray, printToken, printVersion, help);
    }

    private static void AddServices(IServiceCollection services, InputSender input, SafetyController safety, string mode)
    {
        services.AddSingleton(input);
        services.AddSingleton(safety);
        services.AddSingleton<CaptureStore>();
        services.AddSingleton<UiaService>();
        services.AddSingleton(new ServerContext(mode));
    }

    private static void ConfigureServer(ModelContextProtocol.Server.McpServerOptions o)
    {
        o.ServerInfo = new Implementation { Name = AppInfo.Name, Version = AppInfo.Version };
        o.ServerInstructions = AppInfo.Instructions;
    }

    private static void RunStdio(InputSender input, SafetyController safety, TrayIcon tray)
    {
        var builder = Host.CreateApplicationBuilder();
        // stdout carries the protocol; all logging goes to stderr.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        AddServices(builder.Services, input, safety, "stdio");
        builder.Services.AddMcpServer(ConfigureServer)
            .WithStdioServerTransport()
            .WithToolsFromAssembly()
            .WithRequestFilters(ToolErrors.Register);
        using var host = builder.Build();
        tray.QuitRequested = () => QuitHost(host.Services.GetRequiredService<IHostApplicationLifetime>());
        host.Run();
    }

    private static void RunHttp(Options opts, InputSender input, SafetyController safety, TrayIcon tray)
    {
        string token = HttpToken.LoadOrCreate();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, opts.Port));
        AddServices(builder.Services, input, safety, $"http port {opts.Port}");
        builder.Services.AddMcpServer(ConfigureServer)
            .WithHttpTransport()
            .WithToolsFromAssembly()
            .WithRequestFilters(ToolErrors.Register);

        var app = builder.Build();
        var allowedOrigins = new[] { $"http://127.0.0.1:{opts.Port}", $"http://localhost:{opts.Port}" };
        app.Use(async (ctx, next) =>
        {
            // A web page in a browser must not reach the server (DNS rebinding): reject foreign origins.
            string? origin = ctx.Request.Headers.Origin;
            if (!string.IsNullOrEmpty(origin) && !allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (!HttpToken.Matches(ctx.Request.Headers.Authorization, token))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                ctx.Response.Headers.WWWAuthenticate = "Bearer";
                await ctx.Response.WriteAsync("mcp-ui needs \"Authorization: Bearer <token>\"; mcp-ui --print-token shows the token.");
                return;
            }
            await next();
        });
        app.MapMcp("/mcp");
        tray.QuitRequested = () => QuitHost(app.Lifetime);
        app.Start();
        string listening = $"Listening on http://127.0.0.1:{opts.Port}/mcp";
        tray.ShowBalloon(listening);
        if (!ConsoleWindow.OwnedByThisProcess)
            Console.Error.WriteLine($"mcp-ui {AppInfo.Version}: {listening}. Press Ctrl+C to stop.");
        app.WaitForShutdown();
    }

    private static void QuitHost(IHostApplicationLifetime lifetime)
    {
        lifetime.StopApplication();
        // If a client keeps the host busy, end the process anyway.
        _ = Task.Delay(3000).ContinueWith(_ => Environment.Exit(0));
    }

    // In a terminal the message goes to it; with a hidden console of its own, mcp-ui shows a message box.
    private static void ShowMessage(string text, bool error)
    {
        if (!ConsoleWindow.OwnedByThisProcess)
            Console.Error.WriteLine(text);
        else
            MessageBox.Show(text, "mcp-ui", MessageBoxButtons.OK, error ? MessageBoxIcon.Error : MessageBoxIcon.Information);
    }
}

internal static class ConsoleWindow
{
    /// <summary>
    /// Whether this process is alone in its console, which means that Windows made the console for it: a
    /// double click, or a client that starts the server without hiding its window. In a terminal, the
    /// terminal's shell shares the console.
    /// </summary>
    public static bool OwnedByThisProcess { get; } = Win32.GetConsoleWindow() != IntPtr.Zero && Win32.GetConsoleProcessList(new uint[2], 2) == 1;

    public static void Hide() => Win32.ShowWindow(Win32.GetConsoleWindow(), Win32.SW_HIDE);
}

internal static class HttpToken
{
    public static string FilePath => Path.Combine(AppInfo.DataDirectory, "token");

    public static string LoadOrCreate()
    {
        string path = FilePath;
        if (File.Exists(path))
        {
            string t = File.ReadAllText(path).Trim();
            if (t.Length >= 32)
                return t;
        }
        string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        File.WriteAllText(path, token);
        return token;
    }

    public static bool Matches(string? header, string token)
    {
        const string prefix = "Bearer ";
        if (header == null || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        byte[] given = Encoding.UTF8.GetBytes(header[prefix.Length..].Trim());
        byte[] expected = Encoding.UTF8.GetBytes(token);
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }
}
