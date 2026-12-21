using System.Runtime.InteropServices;
using System.Text.Json;
using WincoreServer.Server;
using WincoreServer.State;
using WincoreServer.Uia3;

namespace WincoreServer.Commands;

public static class ElementCommands
{
    public static string ReadPropertyName(JsonElement parameters) =>
        parameters.GetProperty("property").GetString()
            ?? throw new ArgumentException("property is required.");

    public static object? GetProperty(SessionState state, IUIAutomationElement element, JsonElement parameters)
    {
        var propertyName = ReadPropertyName(parameters);

        // Special case: RuntimeId returns dot-joined string
        if (propertyName.Equals("RuntimeId", StringComparison.OrdinalIgnoreCase))
        {
            var runtimeId = element.GetRuntimeId();
            return runtimeId != null ? string.Join(".", runtimeId) : "";
        }

        // Special case: ControlType returns programmatic name (integer ID -> name)
        if (propertyName.Equals("ControlType", StringComparison.OrdinalIgnoreCase))
        {
            return ControlTypeName(element.CurrentControlType);
        }

        // Special case: ClickablePoint returns JSON object; no point → throw, and the
        // client falls back to the bounding-rect centre.
        if (propertyName.Equals("ClickablePoint", StringComparison.OrdinalIgnoreCase))
        {
            return TryGetClickablePoint(element, out var x, out var y)
                ? new { x, y }
                : throw new InvalidOperationException("Element does not have a clickable point.");
        }

        // Special case: ExpandCollapseState returns the readable enum name, used by the
        // client to verify an Expand() call actually opened the control — some legacy
        // Win32 controls report the pattern as available and Expand() succeeds without
        // exception, yet never really open (see patternExpand in extension.ts). Ground
        // truth is the live pattern state; MSAA-only elements (no pattern, e.g. DevExpress
        // group rows) report through LegacyIAccessible.State bits instead. The raw
        // ExpandCollapseState property is deliberately never read on its own: without the
        // pattern UIA returns its default, LeafNode, for every element.
        if (propertyName.Equals("ExpandCollapseState", StringComparison.OrdinalIgnoreCase))
        {
            return PatternCommands.ReadExpandState(element)?.ToString()
                ?? throw new InvalidOperationException("Element does not support ExpandCollapsePattern.");
        }

        // Special case: BoundingRectangle returns JSON object
        if (propertyName.Equals("BoundingRectangle", StringComparison.OrdinalIgnoreCase))
        {
            var r = element.CurrentBoundingRectangle;
            return new
            {
                x = (double)r.left,
                y = (double)r.top,
                width = (double)(r.right - r.left),
                height = (double)(r.bottom - r.top),
            };
        }

        var propertyId = ConditionBuilder.GetPropertyId(propertyName);
        var value = element.GetCurrentPropertyValue(propertyId);

        if (value == null)
        {
            return "";
        }

        // Normalise UIA3 return types for JSON serialization.
        return value switch
        {
            int[] ints => string.Join(".", ints),
            bool b => b,
            int i => i,
            uint u => (long)u,
            double d => double.IsInfinity(d) ? 2147483647.0 : d,
            string s => s,
            // UIA's "not supported" sentinel (element lacks the pattern) is a COM object.
            _ when Marshal.IsComObject(value) => "",
            _ => value.ToString() ?? "",
        };
    }

    public static object? GetTagName(SessionState state, IUIAutomationElement element, JsonElement parameters)
        => ControlTypeName(element.CurrentControlType);

    /// <summary>Programmatic name of a UIA control type ("Button"), or the numeric id when unknown.</summary>
    internal static string ControlTypeName(int controlTypeId) =>
        ConditionBuilder.ControlTypeNameById.TryGetValue(controlTypeId, out var name) ? name : controlTypeId.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads an element's clickable point, mirroring FlaUI's TryGetClickablePoint
    /// (FlaUI.UIA3/UIA3FrameworkAutomationElement.cs:147-176):
    /// <list type="number">
    /// <item>Live <c>IUIAutomationElement.GetClickablePoint</c>.</item>
    /// <item>The <c>ClickablePoint</c> property value (SAFEARRAY of 2 doubles). WPF providers
    /// sometimes answer FALSE from the live call under contention while the property still
    /// holds the point. Skipped with <paramref name="liveOnly"/>.</item>
    /// </list>
    /// A provider failing either call (E_FAIL, UIA_E_NOTSUPPORTED from legacy or Java
    /// providers) counts as "no point"; only a vanished element or window propagates.
    /// </summary>
    internal static bool TryGetClickablePoint(IUIAutomationElement element, out double x, out double y, bool liveOnly = false)
    {
        try
        {
            if (element.GetClickablePoint(out var pt) != 0)
            {
                (x, y) = (pt.x, pt.y);
                return true;
            }
        }
        catch (Exception ex) when (!JsonRpcServer.IsGone(ex))
        {
            // No live point: try the property value.
        }

        if (!liveOnly)
        {
            try
            {
                if (element.GetCurrentPropertyValue(UIA.ClickablePointPropertyId) is double[] { Length: >= 2 } arr)
                {
                    (x, y) = (arr[0], arr[1]);
                    return true;
                }
            }
            catch (Exception ex) when (!JsonRpcServer.IsGone(ex))
            {
                // No point at all.
            }
        }

        (x, y) = (0, 0);
        return false;
    }

    public static object? GetText(SessionState state, IUIAutomationElement element, JsonElement parameters)
    {
        // Prefer TextPattern.DocumentRange.GetText.
        try
        {
            if (element.GetCurrentPattern(UIA.TextPatternId) is IUIAutomationTextPattern tp)
            {
                return tp.DocumentRange.GetText(-1);
            }
        }
        catch { }

        // Fall back to SelectionPattern.GetCurrentSelection()[0].Name.
        try
        {
            if (element.GetCurrentPattern(UIA.SelectionPatternId) is IUIAutomationSelectionPattern sp)
            {
                var selected = sp.GetCurrentSelection();
                if (selected != null && selected.Length > 0)
                {
                    return selected.GetElement(0).get_CurrentName();
                }
            }
        }
        catch { }

        return element.get_CurrentName();
    }

    public static object? GetRect(SessionState state, IUIAutomationElement element, JsonElement parameters)
    {
        var rect = element.CurrentBoundingRectangle;

        return new
        {
            x = (double)rect.left,
            y = (double)rect.top,
            width = (double)(rect.right - rect.left),
            height = (double)(rect.bottom - rect.top),
        };
    }

    public static object? GetRootRect(SessionState state, JsonElement? parameters)
    {
        var root = state.GetLiveRoot();
        if (root == null)
        {
            return new { x = 0.0, y = 0.0, width = 0.0, height = 0.0 };
        }

        var rect = root.CurrentBoundingRectangle;
        return new
        {
            x = (double)rect.left,
            y = (double)rect.top,
            width = (double)(rect.right - rect.left),
            height = (double)(rect.bottom - rect.top),
        };
    }

    public static object? SetFocus(SessionState state, IUIAutomationElement element, JsonElement parameters)
    {
        element.SetFocus();
        return null;
    }

    public static string ReadValue(JsonElement parameters) =>
        parameters.GetProperty("value").GetString() ?? "";

    public static object? SetValue(SessionState state, IUIAutomationElement element, JsonElement parameters)
    {
        var value = ReadValue(parameters);
        if (element.GetCurrentPattern(UIA.ValuePatternId) is IUIAutomationValuePattern vp)
        {
            vp.SetValue(value);
            return null;
        }
        throw new InvalidOperationException("Element does not support ValuePattern.");
    }

    public static object? GetValue(SessionState state, IUIAutomationElement element, JsonElement parameters)
    {
        if (element.GetCurrentPattern(UIA.ValuePatternId) is IUIAutomationValuePattern vp)
        {
            return vp.get_CurrentValue();
        }
        throw new InvalidOperationException("Element does not support ValuePattern.");
    }

    public static object? SendKeys(SessionState state, JsonElement? parameters)
    {
        var p = parameters ?? throw new ArgumentException("Parameters required.");
        var text = p.GetProperty("text").GetString()
            ?? throw new ArgumentException("text is required.");

        System.Windows.Forms.SendKeys.SendWait(text);
        return null;
    }
}
