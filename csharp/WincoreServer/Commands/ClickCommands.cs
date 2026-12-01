using System.Diagnostics;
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
/// focus, an ancestor can vanish mid-walk, and the click must still go ahead.</item>
/// <item><see cref="EnsureOnScreen"/>: scroll an off-screen element into view and wait for
/// it to report on-screen.</item>
/// <item><see cref="ResolvePoint"/>: clickable point, else the bounding-rectangle centre.
/// An element still reporting off-screen is clicked only when it has a live clickable
/// point (UIA computes one only for a visible point).</item>
/// </list>
/// Nothing usable → <see cref="ElementNotInteractableException"/> instead of clicking (0, 0)
/// or an unrelated control. A vanished target or window is never swallowed: it surfaces as
/// the usual stale-element or no-such-window error.
/// </summary>
public static class ClickCommands
{
    public static object? ResolveClickPoint(SessionState state, IUIAutomationElement element, JsonElement parameters)
        => Resolve(new UiaClickTarget(state, element));

    public static object? ResolveProviderClickPoint(ITreeProvider provider, string elementId, JsonElement parameters)
        => Resolve(new ProviderClickTarget(provider, elementId));

    /// <summary>Result sent to the client.</summary>
    public sealed record ClickPoint(double X, double Y, string ControlType, bool IsMenuItem, bool Scrolled);

    // IsOffscreen lags reality: virtualising containers (WPF VirtualizingStackPanel, list
    // views) realise the item asynchronously after ScrollIntoView, and a just-restored
    // window, popup or tab is still laying out.
    internal static int OnScreenPolls = 10;
    internal static int OnScreenPollMs = 25;

    // Total wait for a minimized window to restore. The request loop is synchronous, so a
    // window that ignores SW_RESTORE (hung, or elevated under UIPI) must not stall it long.
    internal const int RestoreBudgetMs = 400;

    internal static ClickPoint Resolve(IClickTarget target)
    {
        var controlType = target.ControlType();
        var isMenuItem = controlType is "MenuItem" or "Menu" or "MenuBar";

        if (!isMenuItem)
        {
            try
            {
                target.PrepareWindow();
            }
            catch (Exception ex) when (UiaErrors.IsExpected(ex) || JsonRpcServer.IsGone(ex))
            {
                // Focus may be refused (forced popup window) or an ancestor may be gone (a
                // closing popup, a rebuilt WPF peer). The target itself is re-read next, so
                // only its own staleness fails the click. Provider targets swallow plugin
                // failures of any type themselves, gated on IsAlive.
            }
        }

        var offscreenReason = EnsureOnScreen(target, out var scrolled);
        var (x, y) = ResolvePoint(target, offscreenReason);
        return new ClickPoint(x, y, controlType, isMenuItem, scrolled);
    }

    /// <summary>
    /// Scrolls an off-screen element into view and waits for it to report on-screen.
    /// Returns null once it does, else the reason it is still off-screen.
    /// </summary>
    internal static string? EnsureOnScreen(IClickTarget target, out bool scrolled)
    {
        scrolled = false;
        if (!target.IsOffscreen()) return null;

        string? scrollFailure = null;
        try
        {
            target.ScrollIntoView();
            scrolled = true;
        }
        catch (Exception ex) when (!JsonRpcServer.IsGone(ex))
        {
            // Normal for elements without ScrollItemPattern (buttons, edits). Still poll:
            // the element may only be waiting for its window or popup to finish layout.
            scrollFailure = ex.Message;
        }

        for (var poll = 0; poll < OnScreenPolls; poll++)
        {
            Thread.Sleep(OnScreenPollMs);
            if (!target.IsOffscreen()) return null;
        }

        return scrollFailure != null
            ? $"Element is off-screen and could not be scrolled into view: {scrollFailure}"
            : "Element is off-screen and is still off-screen after scrolling it into view " +
              "(e.g. its window is minimized or hidden, or it is clipped by its container).";
    }

    /// <summary>
    /// Clickable point, else the bounding-rectangle centre. For an element still reporting
    /// off-screen (<paramref name="offscreenReason"/> set) only a live clickable point counts:
    /// some providers report IsOffscreen=true for visible elements, but UIA computes a live
    /// point only for a visible one, while the rectangle of a scrolled-away item is not.
    /// </summary>
    internal static (double X, double Y) ResolvePoint(IClickTarget target, string? offscreenReason)
    {
        if (target.ClickablePoint(liveOnly: offscreenReason != null) is { } point
            && IsUsablePoint(point.X, point.Y))
        {
            return point;
        }

        if (offscreenReason != null)
        {
            throw new ElementNotInteractableException(offscreenReason);
        }

        if (target.BoundingRect() is { } r && IsUsableRect(r))
        {
            return (r.X + r.Width / 2, r.Y + r.Height / 2);
        }

        throw new ElementNotInteractableException(
            "Element has no clickable point and an empty bounding rectangle, so it cannot be clicked.");
    }

    internal readonly record struct Rect(double X, double Y, double Width, double Height);

    // Negative coordinates are valid (monitors left of / above the primary one).
    internal static bool IsUsableRect(Rect r) =>
        double.IsFinite(r.X) && double.IsFinite(r.Y) && double.IsFinite(r.Width) && double.IsFinite(r.Height)
        && r.Width > 0 && r.Height > 0;

    internal static bool IsUsablePoint(double x, double y) => double.IsFinite(x) && double.IsFinite(y);

    /// <summary>What <see cref="Resolve"/> needs from an element, per tree kind.</summary>
    internal interface IClickTarget
    {
        /// <summary>Control type name, or "" when the element does not report one.</summary>
        string ControlType();

        /// <summary>Restore a minimized top-level window and focus the element's Pane/Window.</summary>
        void PrepareWindow();

        bool IsOffscreen();

        /// <summary>Throws when the element cannot be scrolled (no ScrollItemPattern).</summary>
        void ScrollIntoView();

        /// <summary>
        /// Null when the element has no clickable point. <paramref name="liveOnly"/> skips
        /// any fallback that may hold a stale point.
        /// </summary>
        (double X, double Y)? ClickablePoint(bool liveOnly);

        Rect? BoundingRect();
    }

    internal sealed class UiaClickTarget : IClickTarget
    {
        private readonly IUIAutomationElement _element;
        private readonly Func<IUIAutomationElement, IUIAutomationElement?> _parentOf;

        public UiaClickTarget(SessionState state, IUIAutomationElement element,
            Func<IUIAutomationElement, IUIAutomationElement?>? parentOf = null)
        {
            _element = element;
            _parentOf = parentOf ?? (el => (state.TreeWalker ?? state.Automation.ControlViewWalker).GetParentElement(el));
        }

        // GetCurrentPropertyValue rather than CurrentControlType: one code path for every
        // property this target reads.
        public string ControlType() =>
            ElementCommands.ControlTypeName(Convert.ToInt32(_element.GetCurrentPropertyValue(UIA.ControlTypePropertyId)));

        public void PrepareWindow()
        {
            // One walk up the tree: the first native handle met identifies the top-level
            // window, restored right away; the first keyboard-focusable Pane/Window is the
            // focus target. Each ancestor is read on its own, so one fragile ancestor neither
            // loses what was already found nor leaves the window minimized.
            IUIAutomationElement? focusTarget = null;
            var restored = false;
            for (var el = _element; el != null && (focusTarget == null || !restored); el = ParentOrNull(el))
            {
                if (!restored && TryRead(() => ReadHandle(el), out var hwnd) && hwnd != IntPtr.Zero)
                {
                    RestoreIfMinimized(hwnd);
                    restored = true;
                }
                if (focusTarget == null && TryRead(() => IsFocusablePaneOrWindow(el), out var focusable) && focusable)
                {
                    focusTarget = el;
                }
            }

            focusTarget?.SetFocus();
        }

        private IUIAutomationElement? ParentOrNull(IUIAutomationElement el) =>
            TryRead(() => _parentOf(el), out var parent) ? parent : null;

        private static bool TryRead<T>(Func<T> read, out T value)
        {
            try
            {
                value = read();
                return true;
            }
            catch (Exception ex) when (UiaErrors.IsExpected(ex) || JsonRpcServer.IsGone(ex))
            {
                value = default!;
                return false;
            }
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
        /// back maximized, which a "Normal" request would undo. Waits at most
        /// <see cref="RestoreBudgetMs"/> for the window to leave the iconic state; whether
        /// its content is on-screen yet is <see cref="EnsureOnScreen"/>'s job.
        /// </summary>
        private static void RestoreIfMinimized(IntPtr hwnd)
        {
            var root = GetAncestor(hwnd, GA_ROOT);
            if (root == IntPtr.Zero || !IsIconic(root)) return;

            // ShowWindowAsync posts the request and returns: a hung target UI thread cannot
            // block the synchronous request loop past the budget.
            ShowWindowAsync(root, SW_RESTORE);
            var elapsed = Stopwatch.StartNew();
            var resent = false;
            while (IsIconic(root) && elapsed.ElapsedMilliseconds < RestoreBudgetMs)
            {
                Thread.Sleep(25);
                // A restore sent while a minimize animation is still running can be
                // dropped: re-send once, halfway through the budget.
                if (!resent && elapsed.ElapsedMilliseconds >= RestoreBudgetMs / 2 && IsIconic(root))
                {
                    ShowWindowAsync(root, SW_RESTORE);
                    resent = true;
                }
            }
        }

        public bool IsOffscreen() => _element.GetCurrentPropertyValue(UIA.IsOffscreenPropertyId) is true;

        public void ScrollIntoView() =>
            PatternCommands.Require<IUIAutomationScrollItemPattern>(_element, UIA.ScrollItemPatternId, "ScrollItemPattern")
                .ScrollIntoView();

        public (double X, double Y)? ClickablePoint(bool liveOnly) =>
            ElementCommands.TryGetClickablePoint(_element, out var x, out var y, liveOnly) ? (x, y) : null;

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
        private static extern bool ShowWindowAsync(IntPtr hwnd, int cmdShow);
    }

    /// <summary>
    /// Built only from existing <see cref="ITreeProvider"/> members, so every plugin gets
    /// the server-side click path without an SDK change. <see cref="ITreeProvider.GetProperty"/>
    /// may throw for names a provider does not map, with any exception type (a dictionary
    /// lookup throws KeyNotFoundException): a failure reads as "unknown" while the provider
    /// still reports the element alive. Whether it is gone is <see cref="ITreeProvider.IsAlive"/>'s
    /// call, not the exception type's.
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

        /// <summary>The read's value, or <paramref name="unknown"/> when it fails on a live element.</summary>
        private T ReadOr<T>(Func<T> read, T unknown)
        {
            try
            {
                return read();
            }
            catch (Exception) when (_provider.IsAlive(_elementId))
            {
                return unknown;
            }
        }

        private object? TryGetProperty(string name) => ReadOr(() => _provider.GetProperty(_elementId, name), null);

        public string ControlType() =>
            TryGetProperty("ControlType") is string { Length: > 0 } type
                ? type
                : ReadOr(() => _provider.GetTagName(_elementId) ?? "", "");

        public void PrepareWindow()
        {
            // Plugin code may fail with any exception type (an out-of-process bridge's
            // IOException, a plugin-defined exception): that is a refused focus, not a failed
            // click, while the element itself is still alive.
            try
            {
                var focusId = _provider.FindFirst(_elementId, FocusCondition, "ancestors-or-self");
                if (!string.IsNullOrEmpty(focusId))
                {
                    _provider.RequestFocus(focusId);
                }
            }
            catch (Exception) when (_provider.IsAlive(_elementId))
            {
                // Best effort, as for UIA targets.
            }
        }

        public bool IsOffscreen() => TryGetProperty("IsOffscreen") switch
        {
            bool b => b,
            string s => s.Equals("true", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };

        public void ScrollIntoView() => _provider.ScrollIntoView(_elementId);

        // A provider's point comes straight from its own runtime; there is no stale tier
        // to skip, so liveOnly changes nothing here.
        public (double X, double Y)? ClickablePoint(bool liveOnly) =>
            ReadNumbers(TryGetProperty("ClickablePoint"), "x", "y") is [var x, var y] ? (x, y) : null;

        public Rect? BoundingRect() =>
            ReadNumbers(_provider.GetRect(_elementId), "x", "y", "width", "height") is [var x, var y, var w, var h]
                ? new Rect(x, y, w, h)
                : null;

        /// <summary>
        /// Reads named numeric members of whatever object shape the provider returned. Names
        /// match case-insensitively: a record <c>Rect(X, Y, Width, Height)</c> serialises as
        /// PascalCase, while the SDK documents <c>{ x, y, width, height }</c>.
        /// </summary>
        internal static double[]? ReadNumbers(object? value, params string[] names)
        {
            if (value == null) return null;
            var json = value as JsonElement? ?? JsonSerializer.SerializeToElement(value);
            if (json.ValueKind != JsonValueKind.Object) return null;

            var result = new double[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                var found = false;
                foreach (var prop in json.EnumerateObject())
                {
                    if (prop.Name.Equals(names[i], StringComparison.OrdinalIgnoreCase)
                        && prop.Value.TryGetDouble(out result[i]))
                    {
                        found = true;
                        break;
                    }
                }
                if (!found) return null;
            }
            return result;
        }
    }
}
