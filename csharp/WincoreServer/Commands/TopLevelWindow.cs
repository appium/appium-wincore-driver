using WincoreServer.Server;
using WincoreServer.State;
using WincoreServer.Uia3;

namespace WincoreServer.Commands;

/// <summary>
/// The top-level window an element lives in, found through UI Automation itself: the
/// ancestor whose parent is the desktop root. Used to pick the tree provider that owns
/// the window (<c>OwnsWindow</c> receives its handle and its UIA name, as for page source).
/// </summary>
internal static class TopLevelWindow
{
    /// <summary>
    /// Handle and title of the top-level window containing <paramref name="element"/>, or
    /// <c>(IntPtr.Zero, "")</c> when the element is the desktop itself, has no native
    /// window, or vanished during the walk.
    /// </summary>
    public static (IntPtr Hwnd, string Title) Of(SessionState state, IUIAutomationElement element)
    {
        try
        {
            var walker = state.Automation.ControlViewWalker;
            var root = state.Automation.GetRootElement();
            if (state.Automation.CompareElements(element, root) != 0) return (IntPtr.Zero, "");

            var current = element;
            while (walker.GetParentElement(current) is { } parent
                   && state.Automation.CompareElements(parent, root) == 0)
            {
                current = parent;
            }
            return (current.CurrentNativeWindowHandle, current.get_CurrentName() ?? "");
        }
        catch (Exception ex) when (UiaErrors.IsExpected(ex) || JsonRpcServer.IsGone(ex))
        {
            return (IntPtr.Zero, "");
        }
    }
}
