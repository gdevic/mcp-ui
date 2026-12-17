using System.ComponentModel;
using System.Text;
using McpUi.Automation;
using McpUi.Capture;
using McpUi.Desktop;
using McpUi.Input;
using McpUi.Safety;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using static McpUi.Tools.ToolSupport;
using UIA = Interop.UIAutomationClient;

namespace McpUi.Tools;

[McpServerToolType]
internal sealed class AutomationTools(SafetyController safety, InputSender input, CaptureStore captures, UiaService uia)
{
    private const string WindowHelp = "Window: handle, \"foreground\", \"pid:N\", \"process:name\", \"class:name\" or part of the title; default is the foreground window.";

    private UIA.IUIAutomationElement Root(string? window, string? elementId) =>
        !string.IsNullOrWhiteSpace(elementId) ? uia.Get(elementId) : uia.ElementOfWindow(WindowManager.Resolve(window));

    [McpServerTool(Name = "ui_tree", Title = "Read the UI Automation tree", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the controls of a window (or below an element) from UI Automation: type, name, automation id, class, bounds in desktop pixels, " +
        "value and state, with an element id such as e12 for ui_action. This gives exact text and positions without a screenshot. " +
        "Large applications have deep trees; start shallow and call again on a child element id.")]
    public string Tree(
        [Description(WindowHelp)] string? window = null,
        [Description("Start at this element instead of the window.")] string? element_id = null,
        [Description("How many levels to descend.")] int max_depth = 6,
        [Description("Stop after this many elements.")] int max_elements = 300,
        [Description("Also list elements that are scrolled out of view or hidden.")] bool include_offscreen = false,
        CancellationToken cancellationToken = default)
    {
        return Read(() => uia.Tree(Root(window, element_id), Math.Clamp(max_depth, 1, 50), Math.Clamp(max_elements, 1, 5000), include_offscreen, cancellationToken));
    }

    [McpServerTool(Name = "ui_find", Title = "Find UI elements", ReadOnly = true, OpenWorld = false)]
    [Description("Finds controls in a window by name (case-insensitive, substring unless exact=true), automation id, control type (Button, Edit, " +
        "MenuItem, ListItem, CheckBox, ComboBox, TabItem, Hyperlink, Text, Document, TreeItem, ...) or class, and returns them with element ids for ui_action.")]
    public string Find(
        [Description(WindowHelp)] string? window = null,
        [Description("Search below this element instead of the window.")] string? element_id = null,
        [Description("Text of the element's name (its label or caption).")] string? name = null,
        [Description("Automation id set by the developer.")] string? automation_id = null,
        [Description("Control type, such as Button or Edit.")] string? control_type = null,
        [Description("Window class name of the control.")] string? class_name = null,
        [Description("Match the whole name instead of a part of it.")] bool exact = false,
        [Description("Most results to return.")] int max_results = 20,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(automation_id) && string.IsNullOrEmpty(control_type) && string.IsNullOrEmpty(class_name))
            throw new McpException("Give at least one of name, automation_id, control_type and class_name.");
        return Read(() =>
        {
            var found = uia.Find(Root(window, element_id), name, automation_id, control_type, class_name, exact, Math.Clamp(max_results, 1, 500), cancellationToken);
            if (found.Count == 0)
                return "No matching elements. The control may not be exposed to UI Automation; try ui_tree, read_text or a screenshot.";
            var sb = new StringBuilder();
            sb.Append(found.Count).AppendLine(found.Count == max_results ? " elements (limit reached):" : " elements:");
            foreach (var e in found)
                sb.AppendLine(e.Describe());
            return sb.ToString();
        });
    }

    [McpServerTool(Name = "ui_element_at", Title = "Identify the UI element at a point", ReadOnly = true, OpenWorld = false)]
    [Description("Returns the UI Automation element at a point and its parents, with element ids.")]
    public string ElementAt(
        [Description("Desktop pixels, or image pixels of capture_id.")] double x,
        [Description("Desktop pixels, or image pixels of capture_id.")] double y,
        [Description("Capture whose image coordinates x and y refer to.")] string? capture_id = null)
    {
        var p = captures.Resolve(capture_id, x, y);
        return Read(() =>
        {
            var (element, ancestors) = uia.At(p);
            var sb = new StringBuilder();
            sb.Append("At ").Append(p.X).Append(',').Append(p.Y).Append(": ").AppendLine(element.Describe());
            foreach (var a in ancestors)
                sb.Append("  in ").AppendLine(a.Describe());
            return sb.ToString();
        });
    }

    [McpServerTool(Name = "get_focused_element", Title = "Get the focused element", ReadOnly = true, OpenWorld = false)]
    [Description("Returns the control that has the keyboard focus, which is where type_text and press_keys go.")]
    public string Focused() => Read(() =>
    {
        var e = uia.Focused();
        var window = Native.Win32.GetForegroundWindow();
        return $"Focused element: {e.Describe()}\nForeground window: {WindowLabel(window)}";
    });

    [McpServerTool(Name = "ui_action", Title = "Act on a UI element", Destructive = true, OpenWorld = false)]
    [Description("Acts on an element found by ui_tree, ui_find, ui_element_at or get_focused_element. Actions: " +
        "invoke (press a button or menu item without the mouse), click, double_click, right_click (real mouse clicks at the element), " +
        "focus, set_value (replace the text of an edit box, needs value), get_text (read the full text of a document or edit box), " +
        "toggle (check box), expand, collapse (tree items, combo boxes, menus), select (list, tab or radio item), scroll_into_view, info (all details and supported patterns).")]
    public string Action(
        [Description("Element id such as e12.")] string element_id,
        [Description("invoke, click, double_click, right_click, focus, set_value, get_text, toggle, expand, collapse, select, scroll_into_view or info.")] string action,
        [Description("The value for set_value.")] string? value = null,
        [Description("Longest text that get_text returns.")] int max_length = 20000,
        CancellationToken cancellationToken = default)
    {
        var e = uia.Get(element_id);
        string act = action.Trim().ToLowerInvariant();
        switch (act)
        {
            case "get_text":
                return Read(() => uia.GetText(e, Math.Clamp(max_length, 1, 1_000_000)));
            case "info":
                return Read(() => uia.Details(element_id));
        }

        return Guarded(safety, cancellationToken, scope =>
        {
            var before = uia.Describe(element_id);
            string result = act switch
            {
                "invoke" => uia.Invoke(e),
                "focus" => uia.Focus(e),
                "set_value" => uia.SetValue(e, value ?? throw new McpException("set_value needs value.")),
                "toggle" => uia.Toggle(e),
                "expand" => uia.ExpandCollapse(e, true),
                "collapse" => uia.ExpandCollapse(e, false),
                "select" => uia.Select(e),
                "scroll_into_view" => uia.ScrollIntoView(e),
                "click" or "double_click" or "right_click" => ClickElement(e, act, scope),
                _ => throw new McpException("Unknown action. Use invoke, click, double_click, right_click, focus, set_value, get_text, toggle, expand, collapse, select, scroll_into_view or info."),
            };
            // The action may close the element (a dialog button, for example); then report it as it was.
            ElementSnapshot after;
            try
            {
                Thread.Sleep(50);
                after = uia.Describe(element_id);
            }
            catch (McpException)
            {
                return $"{result} The element is gone now. It was: {before.Describe()}";
            }
            return $"{result} Element now: {after.Describe()}";
        });
    }

    private string ClickElement(UIA.IUIAutomationElement e, string act, SafetyController.ActionScope scope)
    {
        var p = uia.ClickPoint(e);
        EnsureInputAllowed(WindowManager.WindowAt(p));
        input.MoveTo(p.X, p.Y);
        scope.Checkpoint();
        string result;
        switch (act)
        {
            case "double_click": input.Click(MouseButton.Left, 2); result = $"Double-clicked at {p.X},{p.Y}."; break;
            case "right_click": input.Click(MouseButton.Right, 1); result = $"Right-clicked at {p.X},{p.Y}."; break;
            default: input.Click(MouseButton.Left, 1); result = $"Clicked at {p.X},{p.Y}."; break;
        }
        InputSender.WaitForProcessing(WindowManager.WindowAt(p), 5);
        return result;
    }
}
