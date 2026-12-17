using System.Runtime.InteropServices;
using System.Text;
using ModelContextProtocol;
using UIA = Interop.UIAutomationClient;

namespace McpUi.Automation;

internal sealed record ElementSnapshot(
    string Id,
    string ControlType,
    string Name,
    string AutomationId,
    string ClassName,
    Rectangle Bounds,
    bool Enabled,
    bool Focused,
    bool Offscreen,
    string? Value,
    int ProcessId,
    IntPtr NativeHandle)
{
    public string Describe()
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(Id).Append("] ").Append(ControlType);
        if (Name.Length > 0)
            sb.Append(" \"").Append(UiaService.Shorten(Name, 100)).Append('"');
        if (AutomationId.Length > 0)
            sb.Append(" id=").Append(UiaService.Shorten(AutomationId, 60));
        if (ClassName.Length > 0)
            sb.Append(" class=").Append(UiaService.Shorten(ClassName, 40));
        if (!Bounds.IsEmpty)
            sb.Append(" rect=").Append(Bounds.X).Append(',').Append(Bounds.Y).Append(',').Append(Bounds.Width).Append('x').Append(Bounds.Height);
        if (Value != null && Value != Name)
            sb.Append(" value=\"").Append(UiaService.Shorten(Value, 120)).Append('"');
        if (!Enabled)
            sb.Append(" disabled");
        if (Focused)
            sb.Append(" focused");
        if (Offscreen)
            sb.Append(" offscreen");
        return sb.ToString();
    }
}

// UI Automation client: reads the controls of any application that exposes them (Win32, WinForms, WPF,
// UWP, browsers, Electron) and acts on them through their patterns. Elements found by a call get short ids
// such as e12 that later calls can use.
internal sealed class UiaService
{
    private const int MaxRegistry = 20000;

    private readonly UIA.IUIAutomation automation;
    private readonly UIA.IUIAutomationCacheRequest childrenCache;
    private readonly UIA.IUIAutomationCacheRequest elementCache;
    private readonly object sync = new();
    private readonly Dictionary<string, UIA.IUIAutomationElement> registry = [];
    private readonly Queue<string> order = new();
    private int next;

    private static readonly int[] CachedProperties =
    [
        UIA.UIA_PropertyIds.UIA_NamePropertyId,
        UIA.UIA_PropertyIds.UIA_ControlTypePropertyId,
        UIA.UIA_PropertyIds.UIA_AutomationIdPropertyId,
        UIA.UIA_PropertyIds.UIA_ClassNamePropertyId,
        UIA.UIA_PropertyIds.UIA_BoundingRectanglePropertyId,
        UIA.UIA_PropertyIds.UIA_IsEnabledPropertyId,
        UIA.UIA_PropertyIds.UIA_HasKeyboardFocusPropertyId,
        UIA.UIA_PropertyIds.UIA_IsOffscreenPropertyId,
        UIA.UIA_PropertyIds.UIA_ValueValuePropertyId,
        UIA.UIA_PropertyIds.UIA_IsValuePatternAvailablePropertyId,
        UIA.UIA_PropertyIds.UIA_ProcessIdPropertyId,
        UIA.UIA_PropertyIds.UIA_NativeWindowHandlePropertyId,
    ];

    public UiaService()
    {
        var a = new UIA.CUIAutomation8();
        automation = a;
        if (a is UIA.IUIAutomation2 a2)
        {
            // A hung application must not block a tool call for long.
            a2.ConnectionTimeout = 3000;
            a2.TransactionTimeout = 5000;
        }
        childrenCache = MakeCache(UIA.TreeScope.TreeScope_Element);
        elementCache = MakeCache(UIA.TreeScope.TreeScope_Element);
    }

    private UIA.IUIAutomationCacheRequest MakeCache(UIA.TreeScope scope)
    {
        var cr = automation.CreateCacheRequest();
        foreach (int p in CachedProperties)
            cr.AddProperty(p);
        cr.TreeScope = scope;
        cr.TreeFilter = automation.ControlViewCondition;
        return cr;
    }

    public static string Shorten(string s, int max)
    {
        s = s.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    // ---- Registry ----

    private string Register(UIA.IUIAutomationElement e)
    {
        lock (sync)
        {
            string id = "e" + (++next);
            registry[id] = e;
            order.Enqueue(id);
            while (order.Count > MaxRegistry)
                registry.Remove(order.Dequeue());
            return id;
        }
    }

    public UIA.IUIAutomationElement Get(string id)
    {
        lock (sync)
        {
            if (registry.TryGetValue(id.Trim(), out var e))
                return e;
        }
        throw new McpException($"Unknown element id \"{id}\". Ids come from ui_tree, ui_find, ui_element_at and get_focused_element; find the element again.");
    }

    // ---- Snapshots ----

    private static T? Cached<T>(UIA.IUIAutomationElement e, int property)
    {
        try
        {
            object v = e.GetCachedPropertyValue(property);
            return v is T t ? t : default;
        }
        catch (COMException)
        {
            return default;
        }
    }

    private ElementSnapshot Snapshot(UIA.IUIAutomationElement e, string? existingId = null)
    {
        string name = Cached<string>(e, UIA.UIA_PropertyIds.UIA_NamePropertyId) ?? "";
        int type = Cached<int>(e, UIA.UIA_PropertyIds.UIA_ControlTypePropertyId);
        string aid = Cached<string>(e, UIA.UIA_PropertyIds.UIA_AutomationIdPropertyId) ?? "";
        string cls = Cached<string>(e, UIA.UIA_PropertyIds.UIA_ClassNamePropertyId) ?? "";
        var rectArr = Cached<double[]>(e, UIA.UIA_PropertyIds.UIA_BoundingRectanglePropertyId);
        var bounds = rectArr is { Length: 4 }
            ? new Rectangle((int)rectArr[0], (int)rectArr[1], (int)rectArr[2], (int)rectArr[3])
            : Rectangle.Empty;
        bool enabled = Cached<bool>(e, UIA.UIA_PropertyIds.UIA_IsEnabledPropertyId);
        bool focused = Cached<bool>(e, UIA.UIA_PropertyIds.UIA_HasKeyboardFocusPropertyId);
        bool offscreen = Cached<bool>(e, UIA.UIA_PropertyIds.UIA_IsOffscreenPropertyId);
        string? value = Cached<bool>(e, UIA.UIA_PropertyIds.UIA_IsValuePatternAvailablePropertyId)
            ? Cached<string>(e, UIA.UIA_PropertyIds.UIA_ValueValuePropertyId)
            : null;
        int pid = Cached<int>(e, UIA.UIA_PropertyIds.UIA_ProcessIdPropertyId);
        int hwnd = Cached<int>(e, UIA.UIA_PropertyIds.UIA_NativeWindowHandlePropertyId);
        return new ElementSnapshot(existingId ?? Register(e), ControlTypeName(type), name, aid, cls, bounds, enabled, focused, offscreen, value, pid, new IntPtr(hwnd));
    }

    private UIA.IUIAutomationElement Refresh(UIA.IUIAutomationElement e)
    {
        try
        {
            return e.BuildUpdatedCache(elementCache);
        }
        catch (COMException ex)
        {
            throw Gone(ex);
        }
    }

    private static McpException Gone(COMException ex) => new(
        (uint)ex.HResult == 0x80040201
            ? "The element is no longer available (UIA_E_ELEMENTNOTAVAILABLE): the window or control has closed or changed. Find it again."
            : $"UI Automation failed: {ex.Message}");

    /// <summary>Current state of an element that already has an id.</summary>
    public ElementSnapshot Describe(string id) => Snapshot(Refresh(Get(id)), id.Trim());

    public ElementSnapshot FromWindow(IntPtr hwnd)
    {
        try
        {
            return Snapshot(automation.ElementFromHandleBuildCache(hwnd, elementCache));
        }
        catch (COMException ex)
        {
            throw Gone(ex);
        }
    }

    public UIA.IUIAutomationElement ElementOfWindow(IntPtr hwnd)
    {
        try
        {
            return automation.ElementFromHandle(hwnd);
        }
        catch (COMException ex)
        {
            throw Gone(ex);
        }
    }

    public (ElementSnapshot element, IReadOnlyList<ElementSnapshot> ancestors) At(Point p)
    {
        UIA.IUIAutomationElement e;
        try
        {
            e = automation.ElementFromPointBuildCache(new UIA.tagPOINT { x = p.X, y = p.Y }, elementCache);
        }
        catch (COMException ex)
        {
            throw Gone(ex);
        }
        var snap = Snapshot(e);
        var ancestors = new List<ElementSnapshot>();
        var walker = automation.ControlViewWalker;
        var cur = e;
        var root = automation.GetRootElement();
        for (int i = 0; i < 6; i++)
        {
            UIA.IUIAutomationElement? parent;
            try { parent = walker.GetParentElementBuildCache(cur, elementCache); }
            catch (COMException) { break; }
            if (parent == null || automation.CompareElements(parent, root) != 0)
                break;
            ancestors.Add(Snapshot(parent));
            cur = parent;
        }
        return (snap, ancestors);
    }

    public ElementSnapshot Focused()
    {
        try
        {
            return Snapshot(automation.GetFocusedElementBuildCache(elementCache));
        }
        catch (COMException ex)
        {
            throw Gone(ex);
        }
    }

    // ---- Tree ----

    /// <summary>
    /// Walks the control view breadth first up to maxDepth and maxElements, so a large tree shows its upper
    /// structure, then prints it in tree order with indentation.
    /// </summary>
    public string Tree(UIA.IUIAutomationElement root, int maxDepth, int maxElements, bool includeOffscreen, CancellationToken ct)
    {
        var rootSnap = Snapshot(Refresh(root));
        var nodes = new List<(ElementSnapshot snap, int depth, int parent)> { (rootSnap, 0, -1) };
        var elements = new List<UIA.IUIAutomationElement> { root };
        var queue = new Queue<int>();
        queue.Enqueue(0);
        bool truncated = false;
        int skippedOffscreen = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            int idx = queue.Dequeue();
            if (nodes[idx].depth >= maxDepth)
                continue;
            if (sw.ElapsedMilliseconds > 20000)
            {
                truncated = true;
                break;
            }
            UIA.IUIAutomationElementArray? children;
            try
            {
                children = elements[idx].FindAllBuildCache(UIA.TreeScope.TreeScope_Children, automation.ControlViewCondition, childrenCache);
            }
            catch (COMException)
            {
                continue;
            }
            if (children == null)
                continue;
            for (int i = 0; i < children.Length; i++)
            {
                var c = children.GetElement(i);
                if (!includeOffscreen && Cached<bool>(c, UIA.UIA_PropertyIds.UIA_IsOffscreenPropertyId))
                {
                    skippedOffscreen++;
                    continue;
                }
                if (nodes.Count >= maxElements)
                {
                    truncated = true;
                    break;
                }
                nodes.Add((Snapshot(c), nodes[idx].depth + 1, idx));
                elements.Add(c);
                queue.Enqueue(nodes.Count - 1);
            }
            if (truncated)
                break;
        }

        var childLists = new List<int>[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
            childLists[i] = [];
        for (int i = 1; i < nodes.Count; i++)
            childLists[nodes[i].parent].Add(i);

        var sb = new StringBuilder();
        void Print(int i)
        {
            sb.Append(' ', nodes[i].depth * 2).AppendLine(nodes[i].snap.Describe());
            foreach (int c in childLists[i])
                Print(c);
        }
        Print(0);
        if (truncated)
            sb.AppendLine($"(stopped at {nodes.Count} elements; raise max_elements, lower max_depth, or call ui_tree on a child element id)");
        if (skippedOffscreen > 0)
            sb.AppendLine($"({skippedOffscreen} offscreen elements hidden; pass include_offscreen=true to show them)");
        return sb.ToString();
    }

    // ---- Search ----

    public IReadOnlyList<ElementSnapshot> Find(UIA.IUIAutomationElement root, string? name, string? automationId, string? controlType, string? className, bool exactName, int maxResults, CancellationToken ct)
    {
        var conditions = new List<UIA.IUIAutomationCondition> { automation.ControlViewCondition };
        if (!string.IsNullOrEmpty(name))
        {
            var flags = UIA.PropertyConditionFlags.PropertyConditionFlags_IgnoreCase;
            if (!exactName)
                flags |= UIA.PropertyConditionFlags.PropertyConditionFlags_MatchSubstring;
            conditions.Add(automation.CreatePropertyConditionEx(UIA.UIA_PropertyIds.UIA_NamePropertyId, name, flags));
        }
        if (!string.IsNullOrEmpty(automationId))
            conditions.Add(automation.CreatePropertyCondition(UIA.UIA_PropertyIds.UIA_AutomationIdPropertyId, automationId));
        if (!string.IsNullOrEmpty(className))
            conditions.Add(automation.CreatePropertyConditionEx(UIA.UIA_PropertyIds.UIA_ClassNamePropertyId, className, UIA.PropertyConditionFlags.PropertyConditionFlags_IgnoreCase));
        if (!string.IsNullOrEmpty(controlType))
            conditions.Add(automation.CreatePropertyCondition(UIA.UIA_PropertyIds.UIA_ControlTypePropertyId, ControlTypeId(controlType)));

        var condition = conditions.Count == 1 ? conditions[0] : automation.CreateAndConditionFromArray(conditions.ToArray());
        ct.ThrowIfCancellationRequested();
        UIA.IUIAutomationElementArray found;
        try
        {
            found = root.FindAllBuildCache(UIA.TreeScope.TreeScope_Descendants, condition, childrenCache);
        }
        catch (COMException ex)
        {
            throw Gone(ex);
        }
        var result = new List<ElementSnapshot>();
        if (found == null)
            return result;
        for (int i = 0; i < found.Length && result.Count < maxResults; i++)
            result.Add(Snapshot(found.GetElement(i)));
        return result;
    }

    // ---- Patterns ----

    private static T? Pattern<T>(UIA.IUIAutomationElement e, int patternId) where T : class
    {
        try
        {
            return e.GetCurrentPattern(patternId) as T;
        }
        catch (COMException)
        {
            return null;
        }
    }

    public IReadOnlyList<string> SupportedPatterns(UIA.IUIAutomationElement e)
    {
        var names = new List<string>();
        foreach (var (id, n) in PatternNames)
        {
            if (Pattern<object>(e, id) != null)
                names.Add(n);
        }
        return names;
    }

    private static readonly (int id, string name)[] PatternNames =
    [
        (UIA.UIA_PatternIds.UIA_InvokePatternId, "invoke"),
        (UIA.UIA_PatternIds.UIA_ValuePatternId, "value"),
        (UIA.UIA_PatternIds.UIA_TextPatternId, "text"),
        (UIA.UIA_PatternIds.UIA_TogglePatternId, "toggle"),
        (UIA.UIA_PatternIds.UIA_ExpandCollapsePatternId, "expand_collapse"),
        (UIA.UIA_PatternIds.UIA_SelectionItemPatternId, "selection_item"),
        (UIA.UIA_PatternIds.UIA_SelectionPatternId, "selection"),
        (UIA.UIA_PatternIds.UIA_ScrollPatternId, "scroll"),
        (UIA.UIA_PatternIds.UIA_ScrollItemPatternId, "scroll_item"),
        (UIA.UIA_PatternIds.UIA_RangeValuePatternId, "range_value"),
        (UIA.UIA_PatternIds.UIA_WindowPatternId, "window"),
        (UIA.UIA_PatternIds.UIA_TransformPatternId, "transform"),
        (UIA.UIA_PatternIds.UIA_GridPatternId, "grid"),
        (UIA.UIA_PatternIds.UIA_TablePatternId, "table"),
        (UIA.UIA_PatternIds.UIA_LegacyIAccessiblePatternId, "legacy_iaccessible"),
    ];

    public string Invoke(UIA.IUIAutomationElement e)
    {
        var p = Pattern<UIA.IUIAutomationInvokePattern>(e, UIA.UIA_PatternIds.UIA_InvokePatternId);
        if (p != null)
        {
            p.Invoke();
            return "Invoked.";
        }
        var toggle = Pattern<UIA.IUIAutomationTogglePattern>(e, UIA.UIA_PatternIds.UIA_TogglePatternId);
        if (toggle != null)
        {
            toggle.Toggle();
            return $"Toggled (the element has no invoke pattern); state is now {toggle.CurrentToggleState}.";
        }
        var sel = Pattern<UIA.IUIAutomationSelectionItemPattern>(e, UIA.UIA_PatternIds.UIA_SelectionItemPatternId);
        if (sel != null)
        {
            sel.Select();
            return "Selected (the element has no invoke pattern).";
        }
        var ec = Pattern<UIA.IUIAutomationExpandCollapsePattern>(e, UIA.UIA_PatternIds.UIA_ExpandCollapsePatternId);
        if (ec != null)
        {
            if (ec.CurrentExpandCollapseState == UIA.ExpandCollapseState.ExpandCollapseState_Expanded)
                ec.Collapse();
            else
                ec.Expand();
            return "Expanded or collapsed (the element has no invoke pattern).";
        }
        var legacy = Pattern<UIA.IUIAutomationLegacyIAccessiblePattern>(e, UIA.UIA_PatternIds.UIA_LegacyIAccessiblePatternId);
        if (legacy != null)
        {
            legacy.DoDefaultAction();
            return "Ran the default action (the element has no invoke pattern).";
        }
        throw new McpException("The element supports no invoke, toggle, selection or default action. Use action \"click\" to click it with the mouse.");
    }

    public string SetValue(UIA.IUIAutomationElement e, string value)
    {
        var p = Pattern<UIA.IUIAutomationValuePattern>(e, UIA.UIA_PatternIds.UIA_ValuePatternId);
        if (p != null)
        {
            if (p.CurrentIsReadOnly != 0)
                throw new McpException("The element's value is read-only.");
            p.SetValue(value);
            return "Value set.";
        }
        var r = Pattern<UIA.IUIAutomationRangeValuePattern>(e, UIA.UIA_PatternIds.UIA_RangeValuePatternId);
        if (r != null && double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d))
        {
            r.SetValue(d);
            return $"Value set to {d} (range {r.CurrentMinimum} to {r.CurrentMaximum}).";
        }
        var legacy = Pattern<UIA.IUIAutomationLegacyIAccessiblePattern>(e, UIA.UIA_PatternIds.UIA_LegacyIAccessiblePatternId);
        if (legacy != null)
        {
            legacy.SetValue(value);
            return "Value set through the legacy accessibility interface.";
        }
        throw new McpException("The element has no value pattern. Focus it and use type_text instead.");
    }

    public string GetText(UIA.IUIAutomationElement e, int maxLength)
    {
        var t = Pattern<UIA.IUIAutomationTextPattern>(e, UIA.UIA_PatternIds.UIA_TextPatternId);
        if (t != null)
        {
            string text = t.DocumentRange.GetText(maxLength);
            var sel = t.GetSelection();
            string selection = "";
            if (sel != null && sel.Length > 0)
            {
                string s = sel.GetElement(0).GetText(2000);
                if (s.Length > 0)
                    selection = $"\n--- selected text ---\n{s}";
            }
            return text + selection;
        }
        var v = Pattern<UIA.IUIAutomationValuePattern>(e, UIA.UIA_PatternIds.UIA_ValuePatternId);
        if (v != null)
        {
            string s = v.CurrentValue ?? "";
            return s.Length > maxLength ? s[..maxLength] : s;
        }
        var legacy = Pattern<UIA.IUIAutomationLegacyIAccessiblePattern>(e, UIA.UIA_PatternIds.UIA_LegacyIAccessiblePatternId);
        if (legacy != null && !string.IsNullOrEmpty(legacy.CurrentValue))
            return legacy.CurrentValue;
        return e.CurrentName ?? "";
    }

    public string Toggle(UIA.IUIAutomationElement e)
    {
        var p = Pattern<UIA.IUIAutomationTogglePattern>(e, UIA.UIA_PatternIds.UIA_TogglePatternId)
            ?? throw new McpException("The element has no toggle pattern.");
        p.Toggle();
        return $"Toggled; state is now {p.CurrentToggleState.ToString().Replace("ToggleState_", "").ToLowerInvariant()}.";
    }

    public string ExpandCollapse(UIA.IUIAutomationElement e, bool expand)
    {
        var p = Pattern<UIA.IUIAutomationExpandCollapsePattern>(e, UIA.UIA_PatternIds.UIA_ExpandCollapsePatternId)
            ?? throw new McpException("The element has no expand/collapse pattern.");
        if (expand)
            p.Expand();
        else
            p.Collapse();
        return expand ? "Expanded." : "Collapsed.";
    }

    public string Select(UIA.IUIAutomationElement e)
    {
        var p = Pattern<UIA.IUIAutomationSelectionItemPattern>(e, UIA.UIA_PatternIds.UIA_SelectionItemPatternId)
            ?? throw new McpException("The element has no selection item pattern.");
        p.Select();
        return "Selected.";
    }

    public string ScrollIntoView(UIA.IUIAutomationElement e)
    {
        var p = Pattern<UIA.IUIAutomationScrollItemPattern>(e, UIA.UIA_PatternIds.UIA_ScrollItemPatternId)
            ?? throw new McpException("The element has no scroll item pattern.");
        p.ScrollIntoView();
        return "Scrolled into view.";
    }

    public string Focus(UIA.IUIAutomationElement e)
    {
        try
        {
            e.SetFocus();
        }
        catch (COMException ex)
        {
            throw Gone(ex);
        }
        return "Focused.";
    }

    /// <summary>The point to click on an element: its clickable point, or the centre of its bounds.</summary>
    public Point ClickPoint(UIA.IUIAutomationElement e)
    {
        try
        {
            if (e.GetClickablePoint(out var pt) != 0)
                return new Point(pt.x, pt.y);
        }
        catch (COMException)
        {
        }
        var r = e.CurrentBoundingRectangle;
        if (r.right <= r.left || r.bottom <= r.top)
            throw new McpException("The element has no position on the screen (it may be offscreen or collapsed).");
        return new Point((r.left + r.right) / 2, (r.top + r.bottom) / 2);
    }

    public string Details(string id)
    {
        var e = Get(id);
        var snap = Describe(id);
        var sb = new StringBuilder(snap.Describe()).AppendLine();
        sb.Append("patterns: ").AppendLine(string.Join(", ", SupportedPatterns(e)));
        try
        {
            string help = e.CurrentHelpText ?? "";
            if (help.Length > 0)
                sb.Append("help: ").AppendLine(help);
            string acc = e.CurrentAcceleratorKey ?? "", access = e.CurrentAccessKey ?? "";
            if (acc.Length > 0 || access.Length > 0)
                sb.Append("keys: accelerator=").Append(acc).Append(" access=").AppendLine(access);
            sb.Append("process: ").Append(e.CurrentProcessId).Append(" framework: ").AppendLine(e.CurrentFrameworkId);
            var toggle = Pattern<UIA.IUIAutomationTogglePattern>(e, UIA.UIA_PatternIds.UIA_TogglePatternId);
            if (toggle != null)
                sb.Append("toggle state: ").AppendLine(toggle.CurrentToggleState.ToString().Replace("ToggleState_", "").ToLowerInvariant());
            var ec = Pattern<UIA.IUIAutomationExpandCollapsePattern>(e, UIA.UIA_PatternIds.UIA_ExpandCollapsePatternId);
            if (ec != null)
                sb.Append("expand state: ").AppendLine(ec.CurrentExpandCollapseState.ToString().Replace("ExpandCollapseState_", "").ToLowerInvariant());
            var range = Pattern<UIA.IUIAutomationRangeValuePattern>(e, UIA.UIA_PatternIds.UIA_RangeValuePatternId);
            if (range != null)
                sb.Append("range: ").Append(range.CurrentValue).Append(" (").Append(range.CurrentMinimum).Append(" to ").Append(range.CurrentMaximum).AppendLine(")");
            var selItem = Pattern<UIA.IUIAutomationSelectionItemPattern>(e, UIA.UIA_PatternIds.UIA_SelectionItemPatternId);
            if (selItem != null)
                sb.Append("selected: ").AppendLine(selItem.CurrentIsSelected != 0 ? "yes" : "no");
        }
        catch (COMException ex)
        {
            throw Gone(ex);
        }
        return sb.ToString();
    }

    // ---- Control types ----

    private static readonly string[] ControlTypes =
    [
        "Button", "Calendar", "CheckBox", "ComboBox", "Edit", "Hyperlink", "Image", "ListItem", "List", "Menu",
        "MenuBar", "MenuItem", "ProgressBar", "RadioButton", "ScrollBar", "Slider", "Spinner", "StatusBar", "Tab", "TabItem",
        "Text", "ToolBar", "ToolTip", "Tree", "TreeItem", "Custom", "Group", "Thumb", "DataGrid", "DataItem",
        "Document", "SplitButton", "Window", "Pane", "Header", "HeaderItem", "Table", "TitleBar", "Separator", "SemanticZoom",
        "AppBar",
    ];

    public static string ControlTypeName(int id)
    {
        int i = id - 50000;
        return i >= 0 && i < ControlTypes.Length ? ControlTypes[i] : $"Type{id}";
    }

    public static int ControlTypeId(string name)
    {
        int i = Array.FindIndex(ControlTypes, t => t.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (i < 0)
            throw new McpException($"Unknown control type \"{name}\". Known types: {string.Join(", ", ControlTypes)}.");
        return 50000 + i;
    }
}
