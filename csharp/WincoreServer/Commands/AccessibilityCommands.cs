using System.Runtime.InteropServices;
using System.Text.Json;
using WincoreServer.State;

namespace WincoreServer.Commands;

/// <summary>
/// Fallback for legacy controls (Janus/ComponentOne-era ActiveX grids, custom-drawn
/// Win32 controls, etc.) that expose zero UIA children AND zero Win32 child windows.
/// Many of these still implement a hand-written IAccessible (MSAA) for screen-reader
/// compliance, exposing rows/cells as "simple children" — an integer childId with no
/// HWND and no IDispatch of its own. UIA's MSAA proxy doesn't surface those, and
/// EnumChildWindows can never see them either, since a simple child has no window at
/// all. This walks the raw IAccessible tree directly via AccessibleObjectFromWindow.
/// If accChildCount is 0 here too, the control paints its own content with no
/// accessibility tree either, and there is no structural data left to recover — fall
/// back to image- or coordinate-based interaction instead.
/// </summary>
public static class AccessibilityCommands
{
    private const uint OBJID_CLIENT = unchecked((uint)-4);
    private static readonly Guid IID_IAccessible = new("618736E0-3C3D-11CF-810C-00AA00389B71");

    // Bounds recursion against controls that report a huge or cyclic accessible
    // tree (some legacy grids report every visible cell as a "row" child).
    private const int MaxDepth = 8;
    private const int MaxChildrenPerNode = 1000;

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(
        IntPtr hwnd,
        uint dwId,
        ref Guid riid,
        [MarshalAs(UnmanagedType.IUnknown)] out object? ppvObject);

    // Vtable-order mirrors oleacc.idl's IAccessible exactly (IDispatch slots 0-6 are
    // implicit under InterfaceIsDual). This is the same shape tlbimp would generate
    // for the "Accessibility.IAccessible" interop type — declared by hand here so we
    // don't need a separate COM reference/assembly just for this one fallback.
    [ComImport]
    [Guid("618736E0-3C3D-11CF-810C-00AA00389B71")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IAccessible
    {
        object? accParent { get; }
        int accChildCount { get; }
        object? accChild(object varChild);
        string? accName(object varChild);
        string? accValue(object varChild);
        string? accDescription(object varChild);
        object? accRole(object varChild);
        object? accState(object varChild);
        string? accHelp(object varChild);
        int accHelpTopic(out string? pszHelpFile, object varChild);
        string? accKeyboardShortcut(object varChild);
        object? accFocus { get; }
        object? accSelection { get; }
        string? accDefaultAction(object varChild);
        void accSelect(int flagsSelect, object varChild);
        void accLocation(out int pxLeft, out int pyTop, out int pcxWidth, out int pcyHeight, object varChild);
        object? accNavigate(int navDir, object varStart);
        object? accHitTest(int xLeft, int yTop);
        void accDoDefaultAction(object varChild);
        void set_accName(object varChild, string pszName);
        void set_accValue(object varChild, string pszValue);
    }

    public static object? GetAccessibleChildren(SessionState state, JsonElement? parameters)
    {
        var p = parameters ?? throw new ArgumentException("Parameters required.");
        var elementId = p.GetProperty("elementId").GetString()
            ?? throw new ArgumentException("elementId is required.");

        if (state.Providers.TryResolve(elementId, out _))
        {
            throw new InvalidOperationException(
                "The MSAA (IAccessible) fallback does not apply to tree-provider elements " +
                "— the provider already exposes the full accessible tree.");
        }

        IntPtr hwnd;
        try
        {
            var element = state.GetElement(elementId);
            hwnd = element.CurrentNativeWindowHandle;
        }
        catch (Exception ex)
        {
            // Elements go stale constantly in this system (detached between find and
            // use, GC'd off the element table, RuntimeId no longer resolvable). That's
            // routine, not exceptional — degrade to unsupported instead of failing the
            // whole RPC call.
            return new
            {
                supported = false,
                reason = $"Could not resolve element or its native window handle: {ex.Message}",
            };
        }

        if (hwnd == IntPtr.Zero)
        {
            return new
            {
                supported = false,
                reason = "Element has no native window handle.",
            };
        }

        var riid = IID_IAccessible;
        var hr = AccessibleObjectFromWindow(hwnd, OBJID_CLIENT, ref riid, out var obj);
        if (hr != 0 || obj is not IAccessible root)
        {
            return new
            {
                supported = false,
                reason = $"AccessibleObjectFromWindow(OBJID_CLIENT, IID_IAccessible) failed with hr=0x{hr:X8}.",
            };
        }

        return new { supported = true, node = Describe(root, 0, 0) };
    }

    private static object Describe(IAccessible container, int childId, int depth)
    {
        object self = childId;

        var name = TryInvoke(() => container.accName(self));
        var role = RoleToString(TryInvoke(() => container.accRole(self)));
        var value = TryInvoke(() => container.accValue(self));
        var description = TryInvoke(() => container.accDescription(self));
        var state = StateToString(TryInvoke(() => container.accState(self)));
        var defaultAction = TryInvoke(() => container.accDefaultAction(self));

        int x = 0, y = 0, width = 0, height = 0;
        try
        {
            container.accLocation(out x, out y, out width, out height, self);
        }
        catch { /* not every simple child implements accLocation */ }

        var children = new List<object>();
        int childCount = 0;

        // Simple children (childId != 0) are leaves per the MSAA spec — a plain
        // integer childId has no accessible children of its own.
        if (childId == 0 && depth < MaxDepth)
        {
            childCount = TryInvoke(() => (int?)container.accChildCount) ?? 0;
            var iterationCount = Math.Min(childCount, MaxChildrenPerNode);

            for (var i = 1; i <= iterationCount; i++)
            {
                object? childObj = null;
                try
                {
                    childObj = container.accChild(i);
                }
                catch { /* index gap — skip */ }

                children.Add(childObj is IAccessible childAcc
                    ? Describe(childAcc, 0, depth + 1)
                    : Describe(container, i, depth + 1));
            }
        }

        return new
        {
            name,
            role,
            value,
            description,
            state,
            defaultAction,
            rect = new { x, y, width, height },
            childCount,
            truncated = childCount > MaxChildrenPerNode,
            children,
        };
    }

    private static T? TryInvoke<T>(Func<T?> fn)
    {
        try { return fn(); }
        catch { return default; }
    }

    // The standard MSAA ROLE_SYSTEM_* constants (oleacc.h). accRole can
    // also return a BSTR for custom roles, which we pass through as-is.
    private static readonly Dictionary<int, string> Roles = new()
    {
        [0x01] = "TITLEBAR", [0x02] = "MENUBAR", [0x03] = "SCROLLBAR", [0x04] = "GRIP",
        [0x05] = "SOUND", [0x06] = "CURSOR", [0x07] = "CARET", [0x08] = "ALERT",
        [0x09] = "WINDOW", [0x0A] = "CLIENT", [0x0B] = "MENUPOPUP", [0x0C] = "MENUITEM",
        [0x0D] = "TOOLTIP", [0x0E] = "APPLICATION", [0x0F] = "DOCUMENT", [0x10] = "PANE",
        [0x11] = "CHART", [0x12] = "DIALOG", [0x13] = "BORDER", [0x14] = "GROUPING",
        [0x15] = "SEPARATOR", [0x16] = "TOOLBAR", [0x17] = "STATUSBAR", [0x18] = "TABLE",
        [0x19] = "COLUMNHEADER", [0x1A] = "ROWHEADER", [0x1B] = "COLUMN", [0x1C] = "ROW",
        [0x1D] = "CELL", [0x1E] = "LINK", [0x1F] = "HELPBALLOON", [0x20] = "CHARACTER",
        [0x21] = "LIST", [0x22] = "LISTITEM", [0x23] = "OUTLINE", [0x24] = "OUTLINEITEM",
        [0x25] = "PAGETAB", [0x26] = "PROPERTYPAGE", [0x27] = "INDICATOR", [0x28] = "GRAPHIC",
        [0x29] = "STATICTEXT", [0x2A] = "TEXT", [0x2B] = "PUSHBUTTON", [0x2C] = "CHECKBUTTON",
        [0x2D] = "RADIOBUTTON", [0x2E] = "COMBOBOX", [0x2F] = "DROPLIST", [0x30] = "PROGRESSBAR",
        [0x31] = "DIAL", [0x32] = "HOTKEYFIELD", [0x33] = "SLIDER", [0x34] = "SPINBUTTON",
        [0x35] = "DIAGRAM", [0x36] = "ANIMATION", [0x37] = "EQUATION", [0x38] = "BUTTONDROPDOWN",
        [0x39] = "BUTTONMENU", [0x3A] = "BUTTONDROPDOWNGRID", [0x3B] = "WHITESPACE", [0x3C] = "PAGETABLIST",
        [0x3D] = "CLOCK", [0x3E] = "SPLITBUTTON", [0x3F] = "IPADDRESS", [0x40] = "OUTLINEBUTTON",
    };

    internal static object? RoleToString(object? roleVal)
    {
        if (roleVal is int i) return Roles.TryGetValue(i, out var name) ? name : $"ROLE_{i}";
        return roleVal;
    }

    // The standard MSAA STATE_SYSTEM_* bit flags (oleacc.h).
    private static readonly (int Flag, string Name)[] StateFlags =
    {
        (0x1, "UNAVAILABLE"), (0x2, "SELECTED"), (0x4, "FOCUSED"), (0x8, "PRESSED"),
        (0x10, "CHECKED"), (0x20, "MIXED"), (0x40, "READONLY"), (0x80, "HOTTRACKED"),
        (0x100, "DEFAULT"), (0x200, "EXPANDED"), (0x400, "COLLAPSED"), (0x800, "BUSY"),
        (0x1000, "FLOATING"), (0x2000, "MARQUEED"), (0x4000, "ANIMATED"), (0x8000, "INVISIBLE"),
        (0x10000, "OFFSCREEN"), (0x20000, "SIZEABLE"), (0x40000, "MOVEABLE"), (0x80000, "SELFVOICING"),
        (0x100000, "FOCUSABLE"), (0x200000, "SELECTABLE"), (0x400000, "LINKED"), (0x800000, "TRAVERSED"),
        (0x1000000, "MULTISELECTABLE"), (0x2000000, "EXTSELECTABLE"), (0x4000000, "ALERT_LOW"), (0x8000000, "ALERT_MEDIUM"),
        (0x10000000, "ALERT_HIGH"), (0x20000000, "PROTECTED"), (0x40000000, "HASPOPUP"),
    };

    internal static object? StateToString(object? stateVal)
    {
        if (stateVal is not int mask) return stateVal;
        if (mask == 0) return "NORMAL";

        var names = StateFlags.Where(f => (mask & f.Flag) != 0).Select(f => f.Name).ToList();
        return names.Count > 0 ? string.Join(",", names) : $"STATE_{mask}";
    }
}
