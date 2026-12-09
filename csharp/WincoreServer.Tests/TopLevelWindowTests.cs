using WincoreServer.Commands;
using WincoreServer.Uia3;
using Xunit;

namespace WincoreServer.Tests;

/// <summary>
/// <see cref="TopLevelWindow"/> must return the window an element really lives in. UIA shows
/// an owned dialog as a child of its owner frame, so the desktop's child is the wrong answer
/// for anything inside a dialog.
/// </summary>
public class TopLevelWindowTests
{
    private static readonly IntPtr Frame = new(100);
    private static readonly IntPtr Dialog = new(200);
    private static readonly IntPtr DialogEdit = new(201);

    private static readonly IntPtr DesktopWindow = new(10);

    private readonly FakeElement _desktop = Node("Desktop", DesktopWindow);
    private readonly FakeElement _frame = Node("Main frame", Frame);
    private readonly FakeElement _dialog = Node("Save changes?", Dialog);
    private readonly Dictionary<IUIAutomationElement, IUIAutomationElement> _parents = new();
    private readonly IUIAutomation _automation;
    private readonly UiaFake _automationFake;
    private readonly IUIAutomationTreeWalker _walker;

    // Windows' view: the dialog is owned by the frame, not parented to it, so it is its own root.
    private static IntPtr RootWindowOf(IntPtr hwnd) => hwnd == DialogEdit ? Dialog : hwnd;

    public TopLevelWindowTests()
    {
        // UIA's view: desktop > frame > dialog (owned window shown under its owner).
        _parents[_frame.Element] = _desktop.Element;
        _parents[_dialog.Element] = _frame.Element;

        var (automation, automationFake) = UiaFake.Create<IUIAutomation>();
        automationFake.Members["GetRootElement"] = _ => _desktop.Element;
        automationFake.Members["CompareElements"] = a => ReferenceEquals(a![0], a[1]) ? 1 : 0;
        automationFake.Members["ElementFromHandle"] = a => (IntPtr)a![0]! == Dialog ? _dialog.Element
            : (IntPtr)a[0]! == Frame ? _frame.Element : null;
        _automation = automation;
        _automationFake = automationFake;

        var (walker, walkerFake) = UiaFake.Create<IUIAutomationTreeWalker>();
        walkerFake.Members["GetParentElement"] = a =>
            _parents.TryGetValue((IUIAutomationElement)a![0]!, out var parent) ? parent : null;
        _walker = walker;
    }

    private static FakeElement Node(string name, IntPtr hwnd)
    {
        var node = new FakeElement();
        node.Fake.Members["get_CurrentNativeWindowHandle"] = _ => hwnd;
        node.Fake.Members["get_CurrentName"] = _ => name;
        return node;
    }

    private FakeElement Child(FakeElement parent, IntPtr hwnd = default)
    {
        var child = Node("child", hwnd);
        _parents[child.Element] = parent.Element;
        return child;
    }

    private (IntPtr, string) Of(FakeElement element) =>
        TopLevelWindow.Of(_automation, _walker, element.Element, RootWindowOf);

    [Fact]
    public void WindowlessControlInOwnedDialog_ResolvesToTheDialog_NotItsOwner() =>
        Assert.Equal((Dialog, "Save changes?"), Of(Child(_dialog)));

    [Fact]
    public void ChildWindowControlInOwnedDialog_ResolvesToTheDialogRoot() =>
        Assert.Equal((Dialog, "Save changes?"), Of(Child(_dialog, DialogEdit)));

    [Fact]
    public void TheDialogItself_ResolvesToItself() =>
        Assert.Equal((Dialog, "Save changes?"), Of(_dialog));

    [Fact]
    public void ControlInTheFrame_ResolvesToTheFrame() =>
        Assert.Equal((Frame, "Main frame"), Of(Child(_frame)));

    [Fact]
    public void Desktop_HasNoTopLevelWindow() =>
        Assert.Equal((IntPtr.Zero, ""), Of(_desktop));

    [Fact]
    public void DeepWindowlessChain_ComparesWithTheDesktopOnlyOnce()
    {
        var leaf = _frame;
        for (var i = 0; i < 20; i++) leaf = Child(leaf);

        Assert.Equal((Frame, "Main frame"), Of(leaf));
        Assert.Equal(1, _automationFake.Calls.Count(c => c == "CompareElements"));
    }

    [Fact]
    public void VanishedElement_HasNoTopLevelWindow()
    {
        var gone = Child(_dialog);
        gone.Fake.Members["get_CurrentNativeWindowHandle"] = _ => throw FakeElement.ElementNotAvailable();

        Assert.Equal((IntPtr.Zero, ""), Of(gone));
    }
}
