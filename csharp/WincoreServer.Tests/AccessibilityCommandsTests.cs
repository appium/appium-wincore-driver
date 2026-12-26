using System.Text.Json;
using System.Windows.Forms;
using WincoreServer.Commands;
using WincoreServer.State;
using WincoreServer.Uia3;
using Xunit;

namespace WincoreServer.Tests;

/// <summary>
/// The MSAA (IAccessible) fallback: names of the oleacc.h role and state constants, and
/// what it reports for real native controls. The controls are never shown.
/// </summary>
public class AccessibilityCommandsTests
{
    private const int WS_DISABLED = 0x08000000;
    private const int ES_READONLY = 0x0800;

    private readonly SessionState _state = new();

    private JsonElement GetChildrenOf(IntPtr hwnd)
    {
        var element = new FakeElement();
        element.Fake.Members["get_CurrentNativeWindowHandle"] = _ => hwnd;
        _state.ElementTable.Register("control", element.Element);
        return GetChildrenOf("control");
    }

    private JsonElement GetChildrenOf(string elementId) => JsonSerializer.SerializeToElement(
        AccessibilityCommands.GetAccessibleChildren(_state, JsonSerializer.SerializeToElement(new { elementId })));

    [Theory]
    [InlineData(0x01, "TITLEBAR")]
    [InlineData(0x09, "WINDOW")]
    [InlineData(0x0A, "CLIENT")]
    [InlineData(0x0C, "MENUITEM")]
    [InlineData(0x18, "TABLE")]
    [InlineData(0x19, "COLUMNHEADER")]
    [InlineData(0x1C, "ROW")]
    [InlineData(0x1D, "CELL")]
    [InlineData(0x21, "LIST")]
    [InlineData(0x22, "LISTITEM")]
    [InlineData(0x29, "STATICTEXT")]
    [InlineData(0x2A, "TEXT")]
    [InlineData(0x2B, "PUSHBUTTON")]
    [InlineData(0x2C, "CHECKBUTTON")]
    [InlineData(0x30, "PROGRESSBAR")]
    [InlineData(0x40, "OUTLINEBUTTON")]
    [InlineData(0x41, "ROLE_65")]
    public void Role_HasItsOleaccName(int role, string expected) =>
        Assert.Equal(expected, AccessibilityCommands.RoleToString(role));

    [Fact]
    public void CustomRole_IsReturnedAsIs()
    {
        Assert.Equal("my grid", AccessibilityCommands.RoleToString("my grid"));
        Assert.Null(AccessibilityCommands.RoleToString(null));
    }

    [Theory]
    [InlineData(0, "NORMAL")]
    [InlineData(0x1, "UNAVAILABLE")]
    [InlineData(0x20, "MIXED")]
    [InlineData(0x40, "READONLY")]
    [InlineData(0x200, "EXPANDED")]
    [InlineData(0x400, "COLLAPSED")]
    [InlineData(0x8000, "INVISIBLE")]
    [InlineData(0x10000, "OFFSCREEN")]
    [InlineData(0x100000, "FOCUSABLE")]
    [InlineData(0x200000, "SELECTABLE")]
    [InlineData(UIA.StateSystemProtected, "PROTECTED")]
    [InlineData(0x40000000, "HASPOPUP")]
    [InlineData(0x300002, "SELECTED,FOCUSABLE,SELECTABLE")]
    public void State_HasItsOleaccNames(int state, string expected) =>
        Assert.Equal(expected, AccessibilityCommands.StateToString(state));

    [Theory]
    [InlineData("BUTTON", WS_DISABLED, "PUSHBUTTON", "UNAVAILABLE")]
    [InlineData("EDIT", ES_READONLY, "TEXT", "READONLY")]
    [InlineData("STATIC", 0, "STATICTEXT", "READONLY")]
    [InlineData("LISTBOX", 0, "LIST", "FOCUSABLE")]
    public void NativeControl_IsDescribed(string className, int style, string role, string state)
    {
        var window = new NativeWindow();
        window.CreateHandle(new CreateParams { ClassName = className, Caption = "WinCore MSAA test", Style = style });
        try
        {
            var result = GetChildrenOf(window.Handle);

            Assert.True(result.GetProperty("supported").GetBoolean(), result.ToString());
            var node = result.GetProperty("node");
            Assert.Equal(role, node.GetProperty("role").GetString());
            Assert.Contains(state, node.GetProperty("state").GetString()!.Split(','));
        }
        finally
        {
            window.DestroyHandle();
        }
    }

    [Fact]
    public void ElementWithoutAWindow_IsUnsupported()
    {
        var result = GetChildrenOf(IntPtr.Zero);

        Assert.False(result.GetProperty("supported").GetBoolean());
        Assert.Contains("no native window handle", result.GetProperty("reason").GetString());
    }

    [Fact]
    public void UnknownElement_IsUnsupported_InsteadOfFailing()
    {
        var result = GetChildrenOf("gone");

        Assert.False(result.GetProperty("supported").GetBoolean());
        Assert.Contains("'gone'", result.GetProperty("reason").GetString());
    }
}
