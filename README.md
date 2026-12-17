# mcp-ui: AI access to the Windows desktop (MCP)

[![Release](https://img.shields.io/github/v/release/gdevic/mcp-ui)](https://github.com/gdevic/mcp-ui/releases)
[![Checks](https://github.com/gdevic/mcp-ui/actions/workflows/checks.yml/badge.svg?branch=main)](https://github.com/gdevic/mcp-ui/actions/workflows/checks.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

mcp-ui lets an AI assistant on your computer (Claude Code, or any client that speaks MCP) use the Windows desktop the way you do. The assistant can take screenshots of the whole desktop, a monitor, a window or a region, read text, move and click the mouse, type and press keys, open, arrange and close windows, and start and end programs. mcp-ui runs on Windows 10 and Windows 11, on x64.

## Use

Each release holds a ZIP with one folder, `mcp-ui`, with `mcp-ui.exe`, this README and the LICENSE. The exe contains the .NET runtime, so nothing else has to be installed.

1. Download `mcp-ui-<version>-win-x64.zip` from the [releases](https://github.com/gdevic/mcp-ui/releases) and unzip it into a folder you will keep, for example `%LOCALAPPDATA%\Programs`.
2. In a terminal in the `mcp-ui` folder, run `.\mcp-ui.exe setup`. It adds this copy to Claude Code for all your projects.
3. Start a Claude Code session: one started before `setup` does not have the server. Claude Code starts mcp-ui when the session starts, and its icon appears in the tray.

`.\mcp-ui.exe status` says which copy runs, whether Claude Code has it and from which folder, and whether the emergency stop is on. `.\mcp-ui.exe remove` takes the server out of Claude Code and deletes the HTTP token, which mcp-ui keeps in `%LOCALAPPDATA%\mcp-ui\token`.

Claude Code starts the copy that `setup` was last run from, by its path: after you move or rename that folder, run `setup` again.

A running mcp-ui locks its exe. To update, quit the assistants that use it (or choose Quit mcp-ui in its tray menu), unzip the newer release over the same folder, and start them again.

The exe is not signed, so Windows SmartScreen may warn you when you start it by double-click. `Unblock-File .\mcp-ui.exe` in the folder removes the warning.

## Build from source

Building needs the .NET 8 SDK. Clone the repository into any folder, then build and set up the copy:

```
git clone https://github.com/gdevic/mcp-ui
cd mcp-ui
dotnet publish src\McpUi -c Release -p:SelfContained=true -o publish
.\publish\mcp-ui.exe setup
```

To update the copy after `git pull`, quit the assistants that use it and run the same `dotnet publish` command again. On a computer that has the .NET 8 Desktop and ASP.NET Core runtimes, leaving out `-p:SelfContained=true` makes a much smaller exe that uses them.

## Other assistants

Any MCP client that starts a server over stdio can run `mcp-ui.exe --stdio`. For Claude Desktop, add this to `claude_desktop_config.json`, with the folder of your copy:

```json
{
  "mcpServers": {
    "mcp-ui": { "command": "C:\\path\\to\\mcp-ui\\mcp-ui.exe", "args": ["--stdio"] }
  }
}
```

For clients that connect by URL, `mcp-ui.exe --http` runs a server at `http://127.0.0.1:8765/mcp` (Streamable HTTP), and `--port` chooses another port. Starting the exe by double-click does the same, with its icon in the tray. The server listens only on this computer, and every request needs the header `Authorization: Bearer <token>`. `mcp-ui.exe --print-token` shows the token, and the tray menu copies the URL and the token. The server rejects requests that carry the `Origin` header of a web page, so a web site open in your browser cannot reach it. For Claude Code:

```
claude mcp add --transport http mcp-ui http://127.0.0.1:8765/mcp --header "Authorization: Bearer <token>"
```

| Option | Meaning |
|---|---|
| `setup`, `status`, `remove` | Add this copy to Claude Code, say what is set up, take it out again. |
| `--stdio` | The MCP server over stdin and stdout, as an assistant starts it. |
| `--http`, `--port N` | The MCP server over HTTP on 127.0.0.1, port 8765 by default. |
| `--stop-hotkey KEYS` | The emergency stop hotkey, `shift+esc` by default. |
| `--no-tray` | No tray icon. The hotkey still works. |
| `--print-token`, `--version` | Write the HTTP token or the version and exit. |

## What an assistant can do

| Tool | What it does |
|---|---|
| `screenshot` | A picture of the whole desktop, a monitor, a window or a region, with a `capture_id` |
| `read_text` | The text in an area, read with the OCR engine built into Windows, with the position of each line |
| `list_monitors` | The monitors with their position, size and scaling |
| `list_windows` | The open windows, front to back, with their handle, title, program, position and state |
| `focus_window`, `set_window_state` | A window brought to the front; minimized, maximized, restored or kept on top |
| `move_resize_window`, `close_window` | A window moved or resized; a window asked to close, as its X button does |
| `launch_app`, `kill_process` | A program, document, folder or URL started, with its new window; a process ended |
| `mouse_move`, `mouse_click`, `mouse_drag`, `mouse_scroll` | The mouse moved, clicked (once, twice, with modifier keys), dragged, or its wheel turned |
| `get_cursor_position` | Where the mouse is and what window is under it |
| `type_text`, `press_keys` | Text typed into the focused control; key combinations such as `ctrl+s` or sequences such as `ctrl+a delete` |
| `ui_tree`, `ui_find` | The controls of a window from UI Automation, with their text, type, state and position |
| `ui_element_at`, `get_focused_element` | The control at a point; the control that has the keyboard focus |
| `ui_action` | A control pressed, focused, set, read, checked, expanded, selected or clicked |
| `clipboard_get`, `clipboard_set` | The text, files or picture on the clipboard; text put on it |
| `wait`, `wait_for` | A pause; a wait until a window or control appears or goes, text appears, or the screen stops changing |
| `status` | The version, the emergency stop, the integrity level and the monitors |

- Every coordinate is a physical pixel of the virtual desktop, which covers all monitors. mcp-ui is aware of per-monitor DPI scaling, so on a 2560x1440 screen at 150% the coordinates still run from 0 to 2559 and from 0 to 1439.
- By default a screenshot is scaled down to at most 1568 pixels on its long edge and about 1.15 million pixels in total, so that AI models with a smaller image limit do not scale it down again; `max_size` and `max_pixels` change these limits. The assistant passes the `capture_id` of a screenshot with a position in its image to a mouse tool, and mcp-ui converts it to the desktop. A screenshot of a small region comes back at full resolution, so the assistant zooms in by taking a smaller region.
- A full-screen screenshot at 2560x1440 takes about 150 to 200 ms on my laptop, and a region about 40 ms. mcp-ui scales images by averaging the pixels under each output pixel, which keeps small text legible. A window that is behind other windows is captured with PrintWindow, so the windows in front do not show in its screenshot.
- UI Automation gives the exact text, type, state and position of the controls in Win32, WinForms, WPF and store apps, and in most browsers and Electron programs. Each control gets a short id, such as `e12`, that `ui_action` uses to press, set or read it without the mouse. `read_text` reads what UI Automation cannot see, such as pictures, games and remote desktop windows.
- `type_text` sends each character as a Unicode key event, so any character works with any keyboard layout. Keyboard and mouse tools wait until the program has processed their input before they return, so the next tool sees the result.

## Safety

An assistant that controls the desktop can do anything you can do, so mcp-ui has two controls that stay with you.

Press Shift+Esc to stop all AI input at once. mcp-ui releases any keys and mouse buttons it holds, interrupts the action that is running, and refuses every tool that would change the desktop. The assistant can still take screenshots and read text while it is stopped, and it gets an error that tells it you stopped it. The stop applies to every mcp-ui running on your desktop, for example one for each assistant and one HTTP server. Only the physical key press counts: key events that a program sends, the assistant's own included, do not stop it.

Shift+Esc only stops, so pressing it twice in a hurry does not undo the stop. To resume, right-click the mcp-ui tray icon and choose Resume AI input; the assistant cannot click it while it is stopped. mcp-ui reacts to Shift+Esc only with no other modifier held, so Ctrl+Shift+Esc still opens Task Manager and Esc alone works as usual. While mcp-ui runs, Shift+Esc no longer opens the task manager of Chrome and Edge; `--stop-hotkey` chooses another key.

Each running mcp-ui shows a tray icon. It is green when idle, orange while the assistant uses the mouse or keyboard, and red while the emergency stop is on. Its menu stops and resumes AI input and quits mcp-ui.

## What it cannot do

- **Control elevated programs.** Windows does not let a normal program send input to a program that runs as administrator, and it drops such input without telling the sender. mcp-ui checks the target window first and tells the assistant. To control elevated programs, start mcp-ui as administrator.
- **Use the secure desktop.** Nothing can control the UAC prompts, the lock screen or the Ctrl+Alt+Del screen, and mcp-ui reports when one of them is active. Windows does not let any program send Ctrl+Alt+Del or Win+L.
- **Resume itself.** After the emergency stop, only you can resume AI input, from the tray menu.
- **Be reached from the network.** The HTTP server listens only on 127.0.0.1 and needs the token, and stdio has no network at all.

These limits are in what the program can do at all, and tests hold them, but they are not a guarantee. An assistant with mcp-ui can do anything you can do with the mouse and keyboard in your Windows account: open, change and delete files, send mail from your mail program, change settings, and act on web sites where you are signed in. Text on the screen, such as a web page or a message, is written by others and can mislead an assistant that reads it. Watch what it does, keep the emergency stop in reach, and do not leave it working alone where a mistake would cost you. This code has not had an independent security review.

## Limitations

mcp-ui is tested on Windows 10 22H2. It uses only APIs that are the same on Windows 11, but it has not been tested there.

Captures use GDI, which is fast enough for an assistant that reads one screenshot at a time but not for video. Programs that protect their content from capture, such as some video players, show black.

Clicking a point of an earlier screenshot assumes that the window has not moved since. The assistant should take a new screenshot after anything that changes the layout.

## Tests

```
dotnet test mcp-ui.sln
```

The unit tests check the key-combination parser, the coordinate conversions and the image scaling against golden values, and other tests start the server and talk to it over stdio. These run on every push. Three more tests drive the real desktop through an MCP client: they open Notepad, type, read the text back through UI Automation and OCR, delete it, click with screenshot coordinates and close Notepad without saving, and they check the emergency stop. These tests move the mouse and type, so they run only when the environment variable `MCPUI_E2E` is `1`.

## Project layout

| Path | Contents |
|---|---|
| `src\McpUi\Program.cs` | Command line, the stdio and HTTP hosts, the HTTP token |
| `src\McpUi\Commands.cs` | `setup`, `status` and `remove` |
| `src\McpUi\Tools` | The MCP tools |
| `src\McpUi\Capture` | Screen capture, image scaling and encoding, OCR, the capture store |
| `src\McpUi\Input` | SendInput keyboard and mouse, the key-combination parser, coordinate conversion |
| `src\McpUi\Desktop` | Windows, programs and integrity-level checks |
| `src\McpUi\Automation` | The UI Automation client and element ids |
| `src\McpUi\Safety` | The emergency stop and the tray icon |
| `src\McpUi\Native\Win32.cs` | Win32 declarations |
| `tests\McpUi.Tests` | Unit tests, server tests and the desktop tests |
| `VERSION` | The version, which a release tag must match |
| `.github\workflows` | Checks on every push, and the release |

## License

MIT, see [LICENSE](LICENSE).
