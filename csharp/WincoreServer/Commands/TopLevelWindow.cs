using System.Runtime.InteropServices;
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

    /// <summary>
    /// <see cref="Of(SessionState, IUIAutomationElement)"/> with its collaborators passed in,
    /// for tests. The walk reads each level's native window handle first and compares with
    /// the desktop only at a level that has one, so a deep windowless chain (WPF, WinUI,
    /// Chromium content) costs about two cross-process calls per level.
    /// </summary>
    /// <param name="rootWindowOf">Maps a window handle to its root window (GA_ROOT).</param>
    internal static (IntPtr Hwnd, string Title) Of(
        IUIAutomation automation, IUIAutomationTreeWalker walker, IUIAutomationElement element,
        Func<IntPtr, IntPtr> rootWindowOf)
    {
        try
        {
            IUIAutomationElement? desktop = null;
            for (var current = element; current != null; current = walker.GetParentElement(current))
            {
                var hwnd = current.CurrentNativeWindowHandle;
                if (hwnd == IntPtr.Zero) continue;

                desktop ??= automation.GetRootElement();
                if (automation.CompareElements(current, desktop) != 0) return (IntPtr.Zero, "");

                var root = rootWindowOf(hwnd);
                if (root == IntPtr.Zero) return (IntPtr.Zero, "");

                var title = root == hwnd
                    ? current.get_CurrentName()
                    : automation.ElementFromHandle(root)?.get_CurrentName();
                return (root, title ?? "");
            }
            return (IntPtr.Zero, "");
        }
        catch (Exception ex) when (UiaErrors.IsExpected(ex) || UiaErrors.IsGone(ex))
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
