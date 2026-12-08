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
        return Resolve(state, element, x, y, e => TopLevelWindow.Of(state, e));
    }

    /// <summary>
    /// Builds the result for the UIA element found at the point. The top-level window walk
    /// (<paramref name="windowOf"/>) only serves to ask providers, so it is skipped when
    /// none is attached.
    /// </summary>
    internal static ElementAtPointResult Resolve(SessionState state, IUIAutomationElement? element,
        int x, int y, Func<IUIAutomationElement, (IntPtr Hwnd, string Title)> windowOf)
    {
        // Try-save: the element at a point can vanish at once (tooltip, closing popup);
        // the provider half of the answer is still worth returning.
        var elementId = element != null ? state.TrySaveElementAndReturnId(element) : null;
        if (element == null || !state.Providers.HasAttached)
        {
            return new ElementAtPointResult(elementId, null, null);
        }

        var (hwnd, title) = windowOf(element);
        var (providerName, providerElementId) = hwnd == IntPtr.Zero
            ? (null, null)
            : ResolveProviderElement(state.Providers, hwnd, title, x, y);
        return new ElementAtPointResult(elementId, providerName, providerElementId);
    }

    /// <summary>
    /// The element the attached provider owning <paramref name="hwnd"/> resolves at the
    /// point, if any. A provider that has not implemented
    /// <see cref="Wincore.ServerSdk.ITreeProvider.ElementAtPoint"/> yet returns null; one
    /// that fails is logged and contributes nothing, so the UIA element is still returned.
    /// </summary>
    internal static (string? Name, string? ElementId) ResolveProviderElement(
        ProviderRegistry providers, IntPtr hwnd, string windowTitle, int x, int y) =>
        providers.AskWindowOwner(hwnd, windowTitle, "ElementAtPoint",
            provider => provider.ElementAtPoint(hwnd, windowTitle, x, y)) is { } answer
            ? (answer.Provider.Name, answer.ElementId)
            : (null, null);

    internal static int ReadCoordinate(JsonElement parameters, string name)
    {
        if (parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty(name, out var prop)
            || prop.ValueKind != JsonValueKind.Number)
        {
            throw new ArgumentException($"'{name}' must be a number.");
        }
        // Half a pixel rounds away from zero (2.5 -> 3), not to even. Range-check before
        // the cast: an unchecked cast of a huge value would silently pick a different point.
        var value = Math.Round(prop.GetDouble(), MidpointRounding.AwayFromZero);
        if (!double.IsFinite(value) || value < int.MinValue || value > int.MaxValue)
        {
            throw new ArgumentException($"'{name}' must be a screen coordinate within the 32-bit integer range.");
        }
        return (int)value;
    }
}
