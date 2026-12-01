using System.Text.Json;
using System.Xml;
using Wincore.ServerSdk;
using WincoreServer.Commands;
using WincoreServer.Protocol;
using WincoreServer.State;
using WincoreServer.Uia3;
using Xunit;
using static WincoreServer.Commands.ClickCommands;

namespace WincoreServer.Tests;

/// <summary>
/// resolveClickPoint prepares a pointer click server-side: window restore + focus, scroll
/// into view, clickable point with a rect fallback. The client must never be handed a
/// point for an element that is still off-screen or has no usable geometry.
/// </summary>
public class ClickCommandsTests
{
    static ClickCommandsTests()
    {
        ScrollSettlePolls = 2;
        ScrollSettlePollMs = 1;
    }

    /// <summary>Scriptable click target recording every step the algorithm takes.</summary>
    private sealed class FakeTarget : IClickTarget
    {
        public List<string> Calls { get; } = new();
        public string Type { get; set; } = "Button";
        public Queue<bool> Offscreen { get; } = new();
        public bool OffscreenDefault { get; set; }
        public Exception? ScrollThrows { get; set; }
        public Exception? PrepareThrows { get; set; }
        public (double X, double Y)? Point { get; set; } = (10, 20);
        public Rect? RectValue { get; set; } = new Rect(0, 0, 100, 40);

        public string ControlType() { Calls.Add("ControlType"); return Type; }

        public void PrepareWindow()
        {
            Calls.Add("PrepareWindow");
            if (PrepareThrows != null) throw PrepareThrows;
        }

        public bool IsOffscreen()
        {
            Calls.Add("IsOffscreen");
            return Offscreen.Count > 0 ? Offscreen.Dequeue() : OffscreenDefault;
        }

        public void ScrollIntoView()
        {
            Calls.Add("ScrollIntoView");
            if (ScrollThrows != null) throw ScrollThrows;
        }

        public (double X, double Y)? ClickablePoint() { Calls.Add("ClickablePoint"); return Point; }
        public Rect? BoundingRect() { Calls.Add("BoundingRect"); return RectValue; }
    }

    // ── algorithm ────────────────────────────────────────────────────────────

    [Fact]
    public void OnScreen_FocusesThenReturnsClickablePoint_WithoutScrolling()
    {
        var t = new FakeTarget();

        var result = Resolve(t);

        Assert.Equal(new ClickPoint(10, 20, "Button", false, false), result);
        Assert.Equal(["ControlType", "PrepareWindow", "IsOffscreen", "ClickablePoint"], t.Calls);
    }

    [Fact]
    public void WindowIsPreparedBeforeTheOffscreenCheck()
    {
        // A child of a minimized window reports IsOffscreen until the window is restored.
        var t = new FakeTarget();

        Resolve(t);

        Assert.True(t.Calls.IndexOf("PrepareWindow") < t.Calls.IndexOf("IsOffscreen"));
    }

    [Theory]
    [InlineData("MenuItem")]
    [InlineData("Menu")]
    [InlineData("MenuBar")]
    public void MenuItems_SkipWindowPreparation(string type)
    {
        var t = new FakeTarget { Type = type };

        var result = Resolve(t);

        Assert.True(result.IsMenuItem);
        Assert.DoesNotContain("PrepareWindow", t.Calls);
    }

    [Fact]
    public void RefusedFocus_DoesNotFailTheClick()
    {
        var t = new FakeTarget { PrepareThrows = new InvalidOperationException("focus refused") };

        Assert.Equal(10, Resolve(t).X);
    }

    [Fact]
    public void GoneElementDuringPreparation_Propagates()
    {
        var t = new FakeTarget { PrepareThrows = FakeElement.ElementNotAvailable() };

        Assert.Throws<System.Runtime.InteropServices.COMException>(() => Resolve(t));
    }

    [Fact]
    public void Offscreen_ScrollsIntoView_AndClicksOnceOnScreen()
    {
        var t = new FakeTarget();
        t.Offscreen.Enqueue(true);
        t.Offscreen.Enqueue(false);

        var result = Resolve(t);

        Assert.True(result.Scrolled);
        Assert.Equal(["ControlType", "PrepareWindow", "IsOffscreen", "ScrollIntoView", "IsOffscreen", "ClickablePoint"], t.Calls);
    }

    [Fact]
    public void Offscreen_WaitsForAVirtualisedItemToSettle()
    {
        var t = new FakeTarget();
        t.Offscreen.Enqueue(true);
        t.Offscreen.Enqueue(true);
        t.Offscreen.Enqueue(false);

        Assert.True(Resolve(t).Scrolled);
    }

    [Fact]
    public void StillOffscreenAfterScrolling_Throws_WithoutResolvingAPoint()
    {
        var t = new FakeTarget { OffscreenDefault = true };

        var ex = Assert.Throws<ElementNotInteractableException>(() => Resolve(t));

        Assert.Contains("still off-screen after scrolling", ex.Message);
        Assert.DoesNotContain("ClickablePoint", t.Calls);
        Assert.DoesNotContain("BoundingRect", t.Calls);
    }

    [Fact]
    public void Offscreen_WithoutScrollItemPattern_ThrowsWithTheScrollFailure()
    {
        var t = new FakeTarget
        {
            OffscreenDefault = true,
            ScrollThrows = new InvalidOperationException("Element does not support ScrollItemPattern."),
        };

        var ex = Assert.Throws<ElementNotInteractableException>(() => Resolve(t));

        Assert.Contains("could not be scrolled into view: Element does not support ScrollItemPattern.", ex.Message);
        // No settle polling when the scroll itself failed: one re-check only.
        Assert.Equal(2, t.Calls.Count(c => c == "IsOffscreen"));
    }

    [Fact]
    public void Offscreen_ScrollFails_ButElementIsOnScreenAnyway_StillClicks()
    {
        var t = new FakeTarget { ScrollThrows = new NotSupportedException("no scroll") };
        t.Offscreen.Enqueue(true);
        t.Offscreen.Enqueue(false);

        var result = Resolve(t);

        Assert.False(result.Scrolled);
        Assert.Equal(10, result.X);
    }

    [Fact]
    public void GoneElementDuringScroll_Propagates()
    {
        var t = new FakeTarget { OffscreenDefault = true, ScrollThrows = new KeyNotFoundException() };

        Assert.Throws<KeyNotFoundException>(() => Resolve(t));
    }

    [Fact]
    public void NoClickablePoint_FallsBackToRectCentre_IncludingNegativeMonitorCoordinates()
    {
        var t = new FakeTarget { Point = null, RectValue = new Rect(-400, 100, 80, 40) };

        var result = Resolve(t);

        Assert.Equal((-360d, 120d), (result.X, result.Y));
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(10, 10, 0, 20)]
    [InlineData(10, 10, 20, -1)]
    [InlineData(double.NaN, 10, 20, 20)]
    public void NoClickablePoint_AndUnusableRect_Throws(double x, double y, double w, double h)
    {
        var t = new FakeTarget { Point = null, RectValue = new Rect(x, y, w, h) };

        Assert.Throws<ElementNotInteractableException>(() => Resolve(t));
    }

    // ── UIA adapter ──────────────────────────────────────────────────────────

    private static FakeElement UiaElement(int controlType = UIA.ButtonControlTypeId, bool offscreen = false)
    {
        var el = new FakeElement();
        el.Properties[UIA.ControlTypePropertyId] = controlType;
        el.Properties[UIA.IsOffscreenPropertyId] = offscreen;
        el.Properties[UIA.IsKeyboardFocusablePropertyId] = false;
        el.Properties[UIA.NativeWindowHandlePropertyId] = 0;
        el.Fake.Members["get_CurrentBoundingRectangle"] = _ => new tagRECT { left = 10, top = 20, right = 50, bottom = 40 };
        return el;
    }

    private static object? ResolveUia(FakeElement el, Func<IUIAutomationElement, IUIAutomationElement?>? parentOf = null)
        => Resolve(new UiaClickTarget(new SessionState(), el.Element, parentOf ?? (_ => null)));

    [Fact]
    public void Uia_ReturnsTheLiveClickablePoint()
    {
        var el = UiaElement();
        el.Fake.Members["GetClickablePoint"] = a => { a![0] = new tagPOINT { x = 7, y = 9 }; return 1; };

        var result = (ClickPoint)ResolveUia(el)!;

        Assert.Equal(new ClickPoint(7, 9, "Button", false, false), result);
    }

    [Fact]
    public void Uia_NoClickablePoint_FallsBackToBoundingRectangleCentre()
    {
        var el = UiaElement();
        el.Fake.Members["GetClickablePoint"] = a => { a![0] = default(tagPOINT); return 0; };

        var result = (ClickPoint)ResolveUia(el)!;

        Assert.Equal((30d, 30d), (result.X, result.Y));
    }

    [Fact]
    public void Uia_FocusesTheNearestFocusablePaneOrWindowAncestor()
    {
        var el = UiaElement();
        el.Fake.Members["GetClickablePoint"] = a => { a![0] = new tagPOINT { x = 1, y = 1 }; return 1; };
        var pane = UiaElement(UIA.PaneControlTypeId);
        pane.Properties[UIA.IsKeyboardFocusablePropertyId] = true;
        var focused = false;
        pane.Fake.Members["SetFocus"] = _ => { focused = true; return null; };

        ResolveUia(el, e => ReferenceEquals(e, el.Element) ? pane.Element : null);

        Assert.True(focused);
    }

    [Fact]
    public void Uia_Offscreen_ScrollsWithScrollItemPattern()
    {
        var el = UiaElement(offscreen: true);
        el.Fake.Members["GetClickablePoint"] = a => { a![0] = new tagPOINT { x = 3, y = 4 }; return 1; };
        var (scroll, scrollFake) = UiaFake.Create<IUIAutomationScrollItemPattern>();
        scrollFake.Members["ScrollIntoView"] = _ => { el.Properties[UIA.IsOffscreenPropertyId] = false; return null; };
        el.Patterns[UIA.ScrollItemPatternId] = scroll;

        var result = (ClickPoint)ResolveUia(el)!;

        Assert.True(result.Scrolled);
        Assert.Equal((3d, 4d), (result.X, result.Y));
    }

    [Fact]
    public void Uia_Offscreen_WithoutScrollItemPattern_Throws()
    {
        var el = UiaElement(offscreen: true);

        var ex = Assert.Throws<ElementNotInteractableException>(() => ResolveUia(el));

        Assert.Contains("ScrollItemPattern", ex.Message);
    }

    // ── provider adapter ─────────────────────────────────────────────────────

    [Fact]
    public void Provider_UsesItsClickablePoint_AndFocusesItsPaneAncestor()
    {
        var p = new ClickProvider { ClickablePoint = new { x = 11.0, y = 22.0 }, FocusId = "cp:pane" };

        var result = (ClickPoint)ResolveProviderClickPoint(p, "cp:1", default)!;

        Assert.Equal(new ClickPoint(11, 22, "Button", false, false), result);
        Assert.Contains("RequestFocus:cp:pane", p.Calls);
        Assert.Contains("FindFirst:cp:1:ancestors-or-self", p.Calls);
    }

    [Fact]
    public void Provider_WithoutClickablePoint_UsesRectCentre()
    {
        var p = new ClickProvider { ClickablePointThrows = new NotSupportedException("no point") };

        var result = (ClickPoint)ResolveProviderClickPoint(p, "cp:1", default)!;

        Assert.Equal((50d, 70d), (result.X, result.Y));
    }

    [Fact]
    public void Provider_OffscreenAsString_WithSdkDefaultScroll_Throws()
    {
        var p = new ClickProvider { Offscreen = "True" };

        var ex = Assert.Throws<ElementNotInteractableException>(() => ResolveProviderClickPoint(p, "cp:1", default));

        Assert.Contains("does not support ScrollIntoView", ex.Message);
    }

    [Fact]
    public void Provider_EmptyRectAndNoPoint_Throws()
    {
        var p = new ClickProvider { ClickablePoint = "", Rect = new { x = 0.0, y = 0.0, width = 0.0, height = 0.0 } };

        Assert.Throws<ElementNotInteractableException>(() => ResolveProviderClickPoint(p, "cp:1", default));
    }

    [Fact]
    public void ElementNotInteractable_MapsToItsOwnErrorCode()
    {
        Assert.Equal(
            ErrorCodes.ElementNotInteractable,
            Server.JsonRpcServer.ToErrorCode(new ElementNotInteractableException("x"), () => true));
    }

    /// <summary>Provider with only required members overridden; ScrollIntoView is the SDK default.</summary>
    private sealed class ClickProvider : ITreeProvider
    {
        public List<string> Calls { get; } = new();
        public object? ClickablePoint { get; set; }
        public Exception? ClickablePointThrows { get; set; }
        public object? Offscreen { get; set; } = false;
        public object Rect { get; set; } = new { x = 10.0, y = 50.0, width = 80.0, height = 40.0 };
        public string? FocusId { get; set; }

        public string Name => "cp";
        public IReadOnlyList<string> ElementIdPrefixes { get; } = ["cp:"];
        public bool OwnsElementId(string elementId) => elementId.StartsWith("cp:", StringComparison.Ordinal);
        public bool IsAttached => true;
        public bool OwnsWindow(IntPtr hwnd, string windowTitle) => false;
        public string? GetWindowRootId(IntPtr hwnd, string windowTitle) => null;
        public bool AutoRouteStandardFind => false;
        public bool AutoSwapsPageSource => false;

        public string? FindFirst(string rootElementId, ConditionDto condition, string scope)
        {
            Calls.Add($"FindFirst:{rootElementId}:{scope}");
            return FocusId;
        }

        public IReadOnlyList<string> FindAll(string rootElementId, ConditionDto condition, string scope) => [];
        public object? EvaluateXPath(string rootElementId, string expression, bool multiple) => null;

        public object? GetProperty(string elementId, string propertyName) => propertyName switch
        {
            "ControlType" => "Button",
            "IsOffscreen" => Offscreen,
            "ClickablePoint" => ClickablePointThrows != null ? throw ClickablePointThrows : ClickablePoint,
            _ => null,
        };

        public string GetText(string elementId) => "";
        public string GetTagName(string elementId) => "Button";
        public object GetRect(string elementId) => Rect;
        public string GetToggleState(string elementId) => "Off";
        public bool IsSelected(string elementId) => false;
        public bool IsAlive(string elementId) => true;
        public void Invoke(string elementId) { }
        public void SetValue(string elementId, string value) { }
        public void Select(string elementId) { }
        public void RequestFocus(string elementId) => Calls.Add($"RequestFocus:{elementId}");
        public void Expand(string elementId) { }
        public void BuildPageSourceXml(string rootElementId, XmlDocument doc, XmlElement? parent) { }
        public void Dispose() { }
    }
}
