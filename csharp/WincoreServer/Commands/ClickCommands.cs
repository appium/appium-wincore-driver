using System.Runtime.InteropServices;
using System.Text.Json;
using Wincore.ServerSdk;
using WincoreServer.Protocol;
using WincoreServer.Server;
using WincoreServer.State;
using WincoreServer.Uia3;

namespace WincoreServer.Commands;

/// <summary>
/// <c>resolveClickPoint</c>: everything a pointer click needs before the client synthesises
/// the mouse input, in one round trip. The client only moves the cursor and presses the
/// button (raw input stays on the Node side, see <c>lib/winapi/user32.ts</c>).
///
/// Steps, in order:
/// <list type="number">
/// <item>Read the control type. Menu items skip step 2: focusing an ancestor closes the
/// open popup they live in.</item>
/// <item>Restore the top-level window if it is minimized, then focus the nearest
/// keyboard-focusable Pane/Window ancestor-or-self. Best effort: a forced popup can refuse
/// focus and the click must still go ahead.</item>
/// <item>If the element is off-screen, scroll it into view (ScrollItemPattern) and wait
/// for it to report on-screen. Still off-screen → <see cref="ElementNotInteractableException"/>
/// carrying the scroll failure, so the reason reaches the user's error, not a debug log.</item>
/// <item>Clickable point, else the bounding-rectangle centre. Neither usable →
/// <see cref="ElementNotInteractableException"/> instead of clicking (0, 0).</item>
/// </list>
/// A vanished element / window is never swallowed: it surfaces as the usual stale-element
/// or no-such-window error.
/// </summary>
public static class ClickCommands
{
    public static object? ResolveClickPoint(SessionState state, IUIAutomationElement element, JsonElement parameters)
        => Resolve(new UiaClickTarget(state, element));

    public static object? ResolveProviderClickPoint(ITreeProvider provider, string elementId, JsonElement parameters)
        => Resolve(new ProviderClickTarget(provider, elementId));

    /// <summary>Result sent to the client.</summary>
    public sealed record ClickPoint(double X, double Y, string ControlType, bool IsMenuItem, bool Scrolled);

    // Virtualising containers (WPF VirtualizingStackPanel, list views) realise and lay out
    // the item asynchronously after ScrollIntoView returns; IsOffscreen lags behind.
    internal static int ScrollSettlePolls = 10;
    internal static int ScrollSettlePollMs = 25;

    internal static ClickPoint Resolve(IClickTarget target)
    {
        var controlType = target.ControlType();
        var isMenuItem = controlType is "MenuItem" or "Menu" or "MenuBar";

        if (!isMenuItem)
        {
            BestEffort(target.PrepareWindow);
        }

        var scrolled = false;
        if (target.IsOffscreen())
        {
            string? scrollFailure = null;
            try
            {
                target.ScrollIntoView();
                scrolled = true;
            }
            catch (Exception ex) when (!IsFatal(ex))
            {
                scrollFailure = ex.Message;
            }

            var stillOffscreen = true;
            for (var poll = 0; poll <= ScrollSettlePolls; poll++)
            {
                if (!target.IsOffscreen())
                {
                    stillOffscreen = false;
                    break;
                }
                if (scrollFailure != null || poll == ScrollSettlePolls) break;
                Thread.Sleep(ScrollSettlePollMs);
            }

            if (stillOffscreen)
            {
                throw new ElementNotInteractableException(scrollFailure != null
                    ? $"Element is off-screen and could not be scrolled into view: {scrollFailure}"
                    : "Element is off-screen and is still off-screen after scrolling it into view " +
                      "(e.g. its window is minimized or hidden, or it is clipped by its container).");
            }
        }

        var point = target.ClickablePoint();
        if (point is not { } p)
        {
            var rect = target.BoundingRect();
            if (rect is not { } r || !IsUsableRect(r))
            {
                throw new ElementNotInteractableException(
                    "Element has no clickable point and an empty bounding rectangle, so it cannot be clicked.");
            }
            p = (r.X + r.Width / 2, r.Y + r.Height / 2);
        }

        return new ClickPoint(p.X, p.Y, controlType, isMenuItem, scrolled);
    }

    internal readonly record struct Rect(double X, double Y, double Width, double Height);

    // Negative coordinates are valid (monitors left of / above the primary one).
    internal static bool IsUsableRect(Rect r) =>
        double.IsFinite(r.X) && double.IsFinite(r.Y) && double.IsFinite(r.Width) && double.IsFinite(r.Height)
        && r.Width > 0 && r.Height > 0;

    internal static bool IsUsablePoint(double x, double y) => double.IsFinite(x) && double.IsFinite(y);

    /// <summary>The element or its window is gone: the click must fail with that error.</summary>
    internal static bool IsFatal(Exception ex) => JsonRpcServer.ToErrorCode(ex, () => false) is
        ErrorCodes.ElementNotFound or ErrorCodes.ElementNotAvailable or ErrorCodes.NoSuchWindow;

    private static void BestEffort(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (!IsFatal(ex))
        {
            // Focus may be refused (forced popup window); the click proceeds regardless.
        }
    }

    /// <summary>What <see cref="Resolve"/> needs from an element, per tree kind.</summary>
    internal interface IClickTarget
    {
        string ControlType();

        /// <summary>Restore a minimized top-level window and focus the element's Pane/Window.</summary>
        void PrepareWindow();

        bool IsOffscreen();

        /// <summary>Throws when the element cannot be scrolled (no ScrollItemPattern).</summary>
        void ScrollIntoView();

        /// <summary>Null when the element has no usable clickable point.</summary>
        (double X, double Y)? ClickablePoint();

        Rect? BoundingRect();
    }

    internal sealed class UiaClickTarget : IClickTarget
    {
        private readonly SessionState _state;
        private readonly IUIAutomationElement _element;
        private readonly Func<IUIAutomationElement, IUIAutomationElement?> _parentOf;

        public UiaClickTarget(SessionState state, IUIAutomationElement element,
            Func<IUIAutomationElement, IUIAutomationElement?>? parentOf = null)
        {
            _state = state;
            _element = element;
            _parentOf = parentOf ?? (el => (state.TreeWalker ?? state.Automation.ControlViewWalker).GetParentElement(el));
        }

        public string ControlType()
        {
            var id = Convert.ToInt32(_element.GetCurrentPropertyValue(UIA.ControlTypePropertyId));
            return ConditionBuilder.ControlTypeNameById.TryGetValue(id, out var name) ? name : id.ToString();
        }

        public void PrepareWindow()
        {
            // One walk up the tree: the first keyboard-focusable Pane/Window is the focus
            // target; the first native handle met identifies the top-level window.
            IUIAutomationElement? focusTarget = null;
            var hwnd = IntPtr.Zero;
            for (var el = _element; el != null && (focusTarget == null || hwnd == IntPtr.Zero); el = _parentOf(el))
            {
                if (hwnd == IntPtr.Zero)
                {
                    hwnd = ReadHandle(el);
                }
                if (focusTarget == null && IsFocusablePaneOrWindow(el))
                {
                    focusTarget = el;
                }
            }

            if (hwnd != IntPtr.Zero)
            {
                RestoreIfMinimized(hwnd);
            }
            focusTarget?.SetFocus();
        }

        private static IntPtr ReadHandle(IUIAutomationElement el) =>
            el.GetCurrentPropertyValue(UIA.NativeWindowHandlePropertyId) switch
            {
                int i => new IntPtr(i),
                long l => new IntPtr(l),
                IntPtr p => p,
                _ => IntPtr.Zero,
            };

        private static bool IsFocusablePaneOrWindow(IUIAutomationElement el)
        {
            var type = Convert.ToInt32(el.GetCurrentPropertyValue(UIA.ControlTypePropertyId));
            return type is UIA.PaneControlTypeId or UIA.WindowControlTypeId
                && el.GetCurrentPropertyValue(UIA.IsKeyboardFocusablePropertyId) is true;
        }

        /// <summary>
        /// SW_RESTORE, not WindowPattern Normal: a window minimized from maximized must come
        /// back maximized, which a "Normal" request would undo. Waits (bounded) for the
        /// window to leave the iconic state so the clickable point is read after layout.
        /// </summary>
        private static void RestoreIfMinimized(IntPtr hwnd)
        {
            var root = GetAncestor(hwnd, GA_ROOT);
            if (root == IntPtr.Zero || !IsIconic(root)) return;

            for (var attempt = 0; attempt < 3 && IsIconic(root); attempt++)
            {
                // A restore sent while a minimize animation is still running can be dropped.
                ShowWindow(root, SW_RESTORE);
                for (var poll = 0; poll < 20 && IsIconic(root); poll++)
                {
                    Thread.Sleep(25);
                }
            }
        }

        public bool IsOffscreen() => _element.GetCurrentPropertyValue(UIA.IsOffscreenPropertyId) is true;

        public void ScrollIntoView() =>
            PatternCommands.Require<IUIAutomationScrollItemPattern>(_element, UIA.ScrollItemPatternId, "ScrollItemPattern")
                .ScrollIntoView();

        public (double X, double Y)? ClickablePoint()
        {
            // Same tiers as getProperty ClickablePoint: the live call, then the property
            // value (WPF sometimes answers FALSE live under contention while the property
            // still holds the point).
            if (_element.GetClickablePoint(out var pt) != 0 && IsUsablePoint(pt.x, pt.y))
            {
                return (pt.x, pt.y);
            }
            try
            {
                if (_element.GetCurrentPropertyValue(UIA.ClickablePointPropertyId) is double[] { Length: >= 2 } arr
                    && IsUsablePoint(arr[0], arr[1]))
                {
                    return (arr[0], arr[1]);
                }
            }
            catch (Exception ex) when (!IsFatal(ex))
            {
                // No clickable point: fall back to the rectangle.
            }
            return null;
        }

        public Rect? BoundingRect()
        {
            var r = _element.CurrentBoundingRectangle;
            return new Rect(r.left, r.top, r.right - r.left, r.bottom - r.top);
        }

        private const uint GA_ROOT = 2;
        private const int SW_RESTORE = 9;

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hwnd, int cmdShow);
    }

    /// <summary>
    /// Built only from existing <see cref="ITreeProvider"/> members, so every plugin gets
    /// the server-side click path without an SDK change.
    /// </summary>
    internal sealed class ProviderClickTarget : IClickTarget
    {
        private static readonly ConditionDto FocusCondition = new()
        {
            Type = "and",
            Conditions =
            [
                Property("IsKeyboardFocusable", true),
                new ConditionDto { Type = "or", Conditions = [Property("ControlType", "Pane"), Property("ControlType", "Window")] },
            ],
        };

        private readonly ITreeProvider _provider;
        private readonly string _elementId;

        public ProviderClickTarget(ITreeProvider provider, string elementId)
        {
            _provider = provider;
            _elementId = elementId;
        }

        private static ConditionDto Property(string name, object value) => new()
        {
            Type = "property",
            Property = name,
            Value = JsonSerializer.SerializeToElement(value),
        };

        public string ControlType() =>
            _provider.GetProperty(_elementId, "ControlType") is string { Length: > 0 } type
                ? type
                : _provider.GetTagName(_elementId);

        public void PrepareWindow()
        {
            var focusId = _provider.FindFirst(_elementId, FocusCondition, "ancestors-or-self");
            if (!string.IsNullOrEmpty(focusId))
            {
                _provider.RequestFocus(focusId);
            }
        }

        public bool IsOffscreen() => _provider.GetProperty(_elementId, "IsOffscreen") switch
        {
            bool b => b,
            string s => s.Equals("true", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };

        public void ScrollIntoView() => _provider.ScrollIntoView(_elementId);

        public (double X, double Y)? ClickablePoint()
        {
            object? value;
            try
            {
                value = _provider.GetProperty(_elementId, "ClickablePoint");
            }
            catch (Exception ex) when (!IsFatal(ex))
            {
                return null;
            }
            return ReadNumbers(value, "x", "y") is [var x, var y] && IsUsablePoint(x, y) ? (x, y) : null;
        }

        public Rect? BoundingRect() =>
            ReadNumbers(_provider.GetRect(_elementId), "x", "y", "width", "height") is [var x, var y, var w, var h]
                ? new Rect(x, y, w, h)
                : null;

        /// <summary>Reads named numeric members of whatever object shape the provider returned.</summary>
        private static double[]? ReadNumbers(object? value, params string[] names)
        {
            if (value == null) return null;
            var json = value as JsonElement? ?? JsonSerializer.SerializeToElement(value);
            if (json.ValueKind != JsonValueKind.Object) return null;

            var result = new double[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                if (!json.TryGetProperty(names[i], out var prop) || !prop.TryGetDouble(out result[i]))
                {
                    return null;
                }
            }
            return result;
        }
    }
}
