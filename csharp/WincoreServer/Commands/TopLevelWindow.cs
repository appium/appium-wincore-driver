using System.Runtime.InteropServices;
using WincoreServer.Server;
using WincoreServer.State;
using WincoreServer.Uia3;

namespace WincoreServer.Commands;

/// <summary>
/// The top-level window an element lives in, used to pick the tree provider that owns it
/// (<c>OwnsWindow</c> receives its handle and its UIA name, as for page source).
///
/// The UIA tree cannot answer this alone: UI Automation shows owned windows (modal dialogs,
/// tool windows) as children of their owner frame, so "the ancestor whose parent is the
/// desktop" is the frame, not the dialog the element sits in. Instead the walk stops at the
/// nearest ancestor-or-self that has a native window and asks Windows for that window's
/// root (<c>GetAncestor(GA_ROOT)</c>), which follows parents but never owners.
/// </summary>
internal static class TopLevelWindow
{
    /// <summary>
    /// Handle and title of the top-level window containing <paramref name="element"/>, or
    /// <c>(IntPtr.Zero, "")</c> when the element is the desktop itself, no ancestor has a
    /// native window, or the element vanished during the walk.
    /// </summary>
    public static (IntPtr Hwnd, string Title) Of(SessionState state, IUIAutomationElement element) =>
        Of(state.Automation, state.Automation.ControlViewWalker, element, RootWindowOf);

    internal static (IntPtr Hwnd, string Title) Of(
        IUIAutomation automation, IUIAutomationTreeWalker walker, IUIAutomationElement element,
        Func<IntPtr, IntPtr> rootWindowOf)
    {
        try
        {
            var desktop = automation.GetRootElement();
            for (var current = element;
                 current != null && automation.CompareElements(current, desktop) == 0;
                 current = walker.GetParentElement(current))
            {
                var hwnd = current.CurrentNativeWindowHandle;
                if (hwnd == IntPtr.Zero) continue;

                var root = rootWindowOf(hwnd);
                if (root == IntPtr.Zero) return (IntPtr.Zero, "");

                var title = root == hwnd
                    ? current.get_CurrentName()
                    : automation.ElementFromHandle(root)?.get_CurrentName();
                return (root, title ?? "");
            }
            return (IntPtr.Zero, "");
        }
        catch (Exception ex) when (UiaErrors.IsExpected(ex) || JsonRpcServer.IsGone(ex))
        {
            return (IntPtr.Zero, "");
        }
    }

    /// <summary>
    /// The root window of <paramref name="hwnd"/> (<c>GetAncestor(GA_ROOT)</c>): its top-level
    /// window, following parents but never owners. The server's single import of
    /// <c>GetAncestor</c>; no managed API answers this, and UIA parents owned windows under
    /// their owner.
    /// </summary>
    internal static IntPtr RootWindowOf(IntPtr hwnd) => GetAncestor(hwnd, GA_ROOT);

    private const uint GA_ROOT = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
}
