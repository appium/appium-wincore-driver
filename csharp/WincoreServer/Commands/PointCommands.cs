using System.Runtime.InteropServices;
using System.Text.Json;
using WincoreServer.Plugins;
using WincoreServer.State;
using WincoreServer.Uia3;

namespace WincoreServer.Commands;

/// <summary>
/// <c>elementAtPoint</c>, for <c>windows: elementAtPoint</c>: the element under a screen
/// point as seen by UI Automation (the tree <c>getPageSource</c> renders), plus the
/// element an attached tree provider resolves there when it owns the window under the point.
/// </summary>
public static class PointCommands
{
    /// <summary>Result: the UIA element id, and the tree provider's element (or nulls).</summary>
    public sealed record ElementAtPointResult(string? ElementId, string? ProviderName, string? ProviderElementId);

    public static object? ElementAtPoint(SessionState state, JsonElement? parameters)
    {
        var p = parameters ?? throw new ArgumentException("Parameters required.");
        var x = ReadCoordinate(p, "x");
        var y = ReadCoordinate(p, "y");

        var element = state.Automation.ElementFromPoint(new tagPOINT { x = x, y = y });
        var elementId = element != null ? state.SaveElementAndReturnId(element) : null;

        var hwnd = TopLevelWindowAt(x, y);
        var (providerName, providerElementId) = hwnd == IntPtr.Zero
            ? (null, null)
            : ResolveProviderElement(state.Providers, hwnd, WindowTitle(state, hwnd), x, y);

        return new ElementAtPointResult(elementId, providerName, providerElementId);
    }

    /// <summary>
    /// The element the attached provider owning <paramref name="hwnd"/> resolves at the
    /// point, if any. A provider that has not implemented
    /// <see cref="Wincore.ServerSdk.ITreeProvider.ElementAtPoint"/> yet returns null.
    /// </summary>
    internal static (string? Name, string? ElementId) ResolveProviderElement(
        ProviderRegistry providers, IntPtr hwnd, string windowTitle, int x, int y)
    {
        if (!providers.TryResolveWindow(hwnd, windowTitle, out var provider)) return (null, null);
        var id = provider.ElementAtPoint(hwnd, windowTitle, x, y);
        return id == null ? (null, null) : (provider.Name, id);
    }

    internal static int ReadCoordinate(JsonElement parameters, string name)
    {
        if (parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty(name, out var prop)
            || prop.ValueKind != JsonValueKind.Number
            || !double.IsFinite(prop.GetDouble()))
        {
            throw new ArgumentException($"'{name}' must be a number.");
        }
        return (int)Math.Round(prop.GetDouble());
    }

    /// <summary>
    /// Title as <c>getPageSource</c> / find pass it to <c>OwnsWindow</c>: the UIA name of
    /// the window element.
    /// </summary>
    internal static string WindowTitle(SessionState state, IntPtr hwnd)
    {
        try { return state.Automation.ElementFromHandle(hwnd)?.get_CurrentName() ?? ""; }
        catch { return ""; }
    }

    private static IntPtr TopLevelWindowAt(int x, int y)
    {
        var hwnd = WindowFromPoint(new tagPOINT { x = x, y = y });
        return hwnd == IntPtr.Zero ? IntPtr.Zero : GetAncestor(hwnd, GA_ROOT);
    }

    private const uint GA_ROOT = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(tagPOINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
}
