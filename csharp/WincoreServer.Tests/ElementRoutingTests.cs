using System.Text.Json;
using System.Xml;
using Wincore.ServerSdk;
using WincoreServer.Commands;
using WincoreServer.Plugins;
using WincoreServer.Protocol;
using WincoreServer.Server;
using WincoreServer.State;
using WincoreServer.Uia3;
using Xunit;

namespace WincoreServer.Tests;

/// <summary>
/// Element-scoped commands are routed centrally by <see cref="ElementRoute"/>: an id
/// minted by a tree provider must reach that provider (never the UIA element table),
/// UIA-only commands must reject it uniformly, and capabilities a provider doesn't
/// override must fail with the SDK's default "not supported" error.
/// </summary>
public sealed class ElementRoutingTests : IDisposable
{
    private static readonly HashSet<string> ExpectedUiaOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "maximizeWindow", "minimizeWindow", "restoreWindow", "closeWindow",
        "moveWindow", "resizeWindow", "setWindowRect", "setRootElementFromElementId",
    };

    private readonly CommandDispatcher _dispatcher = new();
    private readonly SessionState _state = new();
    private readonly FakeTreeProvider _fake = new();

    public ElementRoutingTests()
    {
        _state.Providers.Register(_fake);
    }

    public void Dispose() => _fake.Dispose();

    private object? Execute(string method, string json) =>
        _dispatcher.Execute(method, _state, JsonDocument.Parse(json).RootElement);

    [Fact]
    public void Collapse_ProviderElement_ReachesProvider()
    {
        Execute("collapseElement", """{"elementId":"fake:1"}""");

        Assert.Equal(["Collapse:fake:1"], _fake.Calls);
    }

    [Fact]
    public void Toggle_ProviderElement_MapsToInvoke()
    {
        Execute("toggleElement", """{"elementId":"fake:1"}""");

        Assert.Equal(["Invoke:fake:1"], _fake.Calls);
    }

    [Fact]
    public void GetElementValue_ProviderElement_MapsToGetText()
    {
        var result = Execute("getElementValue", """{"elementId":"fake:1"}""");

        Assert.Equal("text-of-fake:1", result);
        Assert.Equal(["GetText:fake:1"], _fake.Calls);
    }

    [Fact]
    public void GetPageSource_UsesTheRequestedProviderElement()
    {
        var result = Execute("getPageSource", """{"elementId":"fake:child"}""");

        Assert.Equal("""<Panel RuntimeId="fake:child" />""", result);
        Assert.Equal(["BuildPageSourceXml:fake:child"], _fake.Calls);
    }

    [Theory]
    [InlineData(true, "45", "27")]
    [InlineData(false, "0", "0")]
    public void GetPageSource_ScopedUiaElementKeepsItsOwnTreeAndWindowOrigin(bool hasSessionRoot, string x, string y)
    {
        if (hasSessionRoot)
        {
            var window = new FakeElement();
            window.Fake.Members["get_CurrentNativeWindowHandle"] = _ => IntPtr.Zero;
            window.Fake.Members["FindFirstBuildCache"] = _ => window.Element;
            window.Properties[UIA.BoundingRectanglePropertyId] = new double[] { 400, 250, 640, 480 };
            _state.SetRoot(window.Element);
        }

        // A provider can claim this child HWND even though UIA minted the requested ID.
        var child = new FakeElement();
        _fake.OwnedWindow = new IntPtr(42);
        child.Fake.Members["get_CurrentNativeWindowHandle"] = _ => _fake.OwnedWindow;
        child.Fake.Members["get_CurrentName"] = _ => "Target";
        child.Fake.Members["FindFirstBuildCache"] = _ => child.Element;
        var (children, array) = UiaFake.Create<IUIAutomationElementArray>();
        array.Members["get_Length"] = _ => 0;
        child.Fake.Members["FindAllBuildCache"] = _ => children;
        child.Properties[UIA.ControlTypePropertyId] = UIA.ButtonControlTypeId;
        child.Properties[UIA.RuntimeIdPropertyId] = new[] { 42, 1, 2 };
        child.Properties[UIA.BoundingRectanglePropertyId] = new double[] { 445, 277, 80, 30 };
        _state.ElementTable.Register("42.1.2", child.Element);

        var doc = new XmlDocument();
        doc.LoadXml(Assert.IsType<string>(Execute("getPageSource", """{"elementId":"42.1.2"}""")));
        var node = doc.DocumentElement!;
        Assert.Equal("Button", node.Name);
        Assert.Equal("42.1.2", node.GetAttribute("RuntimeId"));
        Assert.Equal((x, y, "80", "30"),
            (node.GetAttribute("x"), node.GetAttribute("y"), node.GetAttribute("width"), node.GetAttribute("height")));
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public void GetPageSource_UnknownIdDoesNotFallBackToTheWholeWindow()
    {
        Assert.Throws<UnknownElementException>(() =>
            Execute("getPageSource", """{"elementId":"42.1.2"}"""));
        Assert.Equal("<DummyRoot></DummyRoot>", Execute("getPageSource", "{}"));
    }

    [Fact]
    public void FindItemInContainer_ProviderElement_ReachesProviderWithName()
    {
        var result = Execute("findItemInContainer", """{"elementId":"fake:1","name":"Item 290"}""");

        Assert.Equal("fake:item:Item 290", result);
        Assert.Equal(["FindItemInContainer:fake:1"], _fake.Calls);
    }

    [Fact]
    public void FindItemInContainer_NotOverridden_ThrowsSdkDefaultNotSupported()
    {
        _state.Providers.Register(new MinimalTreeProvider());

        var ex = Assert.Throws<NotSupportedException>(() =>
            Execute("findItemInContainer", """{"elementId":"min:1","name":"Item 290"}"""));

        Assert.Contains("'min' tree provider does not support FindItemInContainer", ex.Message);
    }

    [Fact]
    public void NotOverriddenCapability_ThrowsSdkDefaultNotSupported()
    {
        var ex = Assert.Throws<NotSupportedException>(() =>
            Execute("scrollElementIntoView", """{"elementId":"fake:1"}"""));

        Assert.Contains("'fake' tree provider does not support ScrollIntoView", ex.Message);
    }

    [Fact]
    public void UiaOnlyCommand_ProviderElement_RejectedWithoutCallingProvider()
    {
        var ex = Assert.Throws<NotSupportedException>(() =>
            Execute("maximizeWindow", """{"elementId":"fake:1"}"""));

        Assert.Contains("only supported for UI Automation elements", ex.Message);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public void MissingElementId_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => Execute("collapseElement", "{}"));
    }

    [Fact]
    public void UnknownUiaElementId_ThrowsUnknownElement()
    {
        Assert.Throws<UnknownElementException>(() =>
            Execute("collapseElement", """{"elementId":"42.1.2"}"""));
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public void UiaOnlyRoutes_AreExactlyTheExpectedSet()
    {
        var uiaOnly = _dispatcher.ElementRoutes.Where(r => !r.Value).Select(r => r.Key);

        Assert.Equal(ExpectedUiaOnly.Order(), uiaOnly.Order(), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void EveryProviderRoute_ReachesProvider()
    {
        foreach (var (method, servedByProvider) in _dispatcher.ElementRoutes)
        {
            if (!servedByProvider) continue;
            _fake.Calls.Clear();

            var value = method == "setElementValue" ? "\"x\"" : "1.5";
            var ex = Record.Exception(() => Execute(method,
                $$"""{"elementId":"fake:1","property":"Name","name":"x","value":{{value}}}"""));

            var reached = _fake.Calls.Count > 0
                || ex is NotSupportedException nse && nse.Message.Contains("'fake' tree provider does not support");
            Assert.True(reached, $"'{method}' did not reach the provider (exception: {ex?.GetType().Name}: {ex?.Message}).");
        }
    }

    private static PointCommands.ElementAtPointResult PointIn(SessionState state, int x = 1, int y = 2) =>
        PointCommands.Resolve(state, UiaElement(42, 7).Element, x, y, Window42);

    private static string FocusIn(SessionState state) =>
        FindCommands.ResolveFocused(state, UiaElement(42, 7).Element, Window42);

    private static SessionState StateWith(params ITreeProvider[] providers)
    {
        var state = new SessionState();
        foreach (var provider in providers) state.Providers.Register(provider);
        return state;
    }

    [Fact]
    public void ElementAtPoint_OwningProvider_ResolvesItsElement()
    {
        _fake.OwnedWindow = new IntPtr(42);

        Assert.Equal(new PointCommands.ElementAtPointResult("42.7", "fake", "fake:at:120,80"), PointIn(_state, 120, 80));
        Assert.Equal(["ElementAtPoint:42@120,80"], _fake.Calls);
    }

    [Fact]
    public void ElementAtPoint_WindowNotOwned_SkipsProviders()
    {
        Assert.Equal(new PointCommands.ElementAtPointResult("42.7", null, null), PointIn(_state));
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public void ElementAtPoint_NotOverridden_SdkDefaultContributesNothing()
    {
        var state = StateWith(new MinimalTreeProvider { OwnedWindow = new IntPtr(42) });

        Assert.Equal(new PointCommands.ElementAtPointResult("42.7", null, null), PointIn(state));
    }

    [Fact]
    public void FocusedElement_OwningProvider_AnswersWithItsElement()
    {
        _fake.OwnedWindow = new IntPtr(42);

        Assert.Equal("fake:focused", FocusIn(_state));
        Assert.Equal(["GetFocusedElement:42"], _fake.Calls);
    }

    [Fact]
    public void ElementAtPoint_ProviderFails_ContributesNothing()
    {
        _fake.OwnedWindow = new IntPtr(42);
        _fake.WindowQueryThrows = new InvalidOperationException("bridge disconnected");

        Assert.Equal(new PointCommands.ElementAtPointResult("42.7", null, null), PointIn(_state));
        Assert.Equal(["ElementAtPoint:42@1,2"], _fake.Calls);
    }

    [Fact]
    public void FocusedElement_ProviderFails_FallsBackToUia()
    {
        _fake.OwnedWindow = new IntPtr(42);
        _fake.WindowQueryThrows = new InvalidOperationException("bridge disconnected");

        Assert.Equal("42.7", FocusIn(_state));
        Assert.Equal(["GetFocusedElement:42"], _fake.Calls);
    }

    [Fact]
    public void FocusedElement_WindowNotOwned_FallsBackToUia()
    {
        Assert.Equal("42.7", FocusIn(_state));
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public void FocusedElement_NotOverridden_SdkDefaultFallsBackToUia()
    {
        var state = StateWith(new MinimalTreeProvider { OwnedWindow = new IntPtr(42) });

        Assert.Equal("42.7", FocusIn(state));
    }

    [Fact]
    public void FocusedElement_ProviderCacheMiss_FallsBackToUia()
    {
        _fake.OwnedWindow = new IntPtr(42);
        _fake.WindowQueryThrows = new KeyNotFoundException("not in the provider's cache");

        Assert.Equal("42.7", FocusIn(_state));
    }

    [Fact]
    public void FocusedElement_IsAttachedThrowsKeyNotFound_FallsBackToUia()
    {
        _fake.OwnedWindow = new IntPtr(42);
        _fake.IsAttachedThrows = new KeyNotFoundException("no session");

        Assert.Equal("42.7", FindCommands.ResolveFocused(_state, UiaElement(42, 7).Element, NoWalk));
    }

    [Fact]
    public void FocusedElement_EarlierProviderWindowCheckThrowsKeyNotFound_NextOwnerIsStillAsked()
    {
        var broken = new FakeTreeProvider { OwnsWindowThrows = new KeyNotFoundException("no such window") };
        var owner = new FakeTreeProvider { OwnedWindow = new IntPtr(42) };

        Assert.Equal("fake:focused", FocusIn(StateWith(broken, owner)));
    }

    [Fact]
    public void FocusedElement_EarlierProviderWindowCheckThrows_NextOwnerIsStillAsked()
    {
        var broken = new FakeTreeProvider { OwnsWindowThrows = new InvalidOperationException("bridge disconnected") };
        var owner = new FakeTreeProvider { OwnedWindow = new IntPtr(42) };

        Assert.Equal("fake:focused", FocusIn(StateWith(broken, owner)));
        Assert.Equal(["GetFocusedElement:42"], owner.Calls);
    }

    [Fact]
    public void FocusedElement_FirstOwnerAnswersNull_LaterOwnersAreNotAsked()
    {
        var first = new MinimalTreeProvider { OwnedWindow = new IntPtr(42) };
        var second = new FakeTreeProvider { OwnedWindow = new IntPtr(42) };

        Assert.Equal("42.7", FocusIn(StateWith(first, second)));
        Assert.Empty(second.Calls);
    }

    [Theory]
    [InlineData("""{"x":10.6,"y":3}""", 11)]
    [InlineData("""{"x":2.5,"y":3}""", 3)]
    [InlineData("""{"x":-2.5,"y":3}""", -3)]
    [InlineData("""{"x":-5,"y":3}""", -5)]
    public void ElementAtPoint_ReadsAndRoundsCoordinates(string json, int expected) =>
        Assert.Equal(expected, PointCommands.ReadCoordinate(JsonDocument.Parse(json).RootElement, "x"));

    [Theory]
    [InlineData("""{"y":3}""")]
    [InlineData("""{"x":"10","y":3}""")]
    [InlineData("""{"x":1e20,"y":3}""")]
    [InlineData("""{"x":-2147483649,"y":3}""")]
    public void ElementAtPoint_RejectsMissingOrNonNumericCoordinate(string json) =>
        Assert.Throws<ArgumentException>(() => Execute("elementAtPoint", json));

    [Fact]
    public void ElementAtPoint_StaleProviderAnswer_SurfacesTheError()
    {
        _fake.OwnedWindow = new IntPtr(42);
        _fake.WindowQueryThrows = FakeElement.ElementNotAvailable();

        Assert.Throws<System.Runtime.InteropServices.COMException>(() => PointIn(_state));
    }

    private static FakeElement UiaElement(params int[] runtimeId)
    {
        var element = new FakeElement();
        element.Fake.Members["GetRuntimeId"] = _ => runtimeId;
        return element;
    }

    private static (IntPtr, string) NoWalk(IUIAutomationElement _) =>
        throw new InvalidOperationException("The window walk must be skipped.");

    private static (IntPtr, string) Window42(IUIAutomationElement _) => (new IntPtr(42), "Target");

    [Fact]
    public void ElementAtPoint_NoProviderAttached_SkipsTheWindowWalk()
    {
        var result = PointCommands.Resolve(new SessionState(), UiaElement(42, 7).Element, 1, 2, NoWalk);

        Assert.Equal(new PointCommands.ElementAtPointResult("42.7", null, null), result);
    }

    [Fact]
    public void ElementAtPoint_ProviderOwnsTheWindow_ReturnsBothElements()
    {
        _fake.OwnedWindow = new IntPtr(42);

        var result = PointCommands.Resolve(_state, UiaElement(42, 7).Element, 1, 2, Window42);

        Assert.Equal(new PointCommands.ElementAtPointResult("42.7", "fake", "fake:at:1,2"), result);
    }

    [Fact]
    public void ElementAtPoint_UiaElementVanished_ReturnsNothingWithoutFailing()
    {
        _fake.OwnedWindow = new IntPtr(42);
        var vanished = new FakeElement();
        vanished.Fake.Members["GetRuntimeId"] = _ => throw FakeElement.ElementNotAvailable();

        var result = PointCommands.Resolve(_state, vanished.Element, 1, 2, NoWalk);

        Assert.Equal(new PointCommands.ElementAtPointResult(null, null, null), result);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public void ElementAtPoint_OwnsWindowThrows_ReturnsTheUiaElement()
    {
        _fake.OwnedWindow = new IntPtr(42);
        _fake.OwnsWindowThrows = new InvalidOperationException("bridge disconnected");

        var result = PointCommands.Resolve(_state, UiaElement(42, 7).Element, 1, 2, Window42);

        Assert.Equal(new PointCommands.ElementAtPointResult("42.7", null, null), result);
    }

    [Fact]
    public void Focused_OwnsWindowThrows_SavesTheUiaElement()
    {
        _fake.OwnedWindow = new IntPtr(42);
        _fake.OwnsWindowThrows = new InvalidOperationException("bridge disconnected");

        Assert.Equal("42.7", FindCommands.ResolveFocused(_state, UiaElement(42, 7).Element, Window42));
    }

    [Fact]
    public void Focused_IsAttachedThrows_SkipsTheWindowWalk()
    {
        _fake.OwnedWindow = new IntPtr(42);
        _fake.IsAttachedThrows = new InvalidOperationException("bridge disconnected");

        Assert.Equal("42.7", FindCommands.ResolveFocused(_state, UiaElement(42, 7).Element, NoWalk));
    }

    [Fact]
    public void Focused_ProviderAnswersWithAForeignId_IsIgnored()
    {
        _fake.OwnedWindow = new IntPtr(42);
        _fake.ForeignAnswer = true;

        Assert.Equal("42.7", FindCommands.ResolveFocused(_state, UiaElement(42, 7).Element, Window42));
    }

    [Fact]
    public void ElementAtPoint_ProviderAnswersWithAForeignId_IsIgnored()
    {
        _fake.OwnedWindow = new IntPtr(42);
        _fake.ForeignAnswer = true;

        var result = PointCommands.Resolve(_state, UiaElement(42, 7).Element, 1, 2, Window42);

        Assert.Equal(new PointCommands.ElementAtPointResult("42.7", null, null), result);
    }

    [Fact]
    public void ElementAtPoint_NoUiaElement_ReturnsNothing()
    {
        _fake.OwnedWindow = new IntPtr(42);

        var result = PointCommands.Resolve(_state, null, 1, 2, NoWalk);

        Assert.Equal(new PointCommands.ElementAtPointResult(null, null, null), result);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public void ElementAtPoint_NoTopLevelWindow_SkipsProviders()
    {
        _fake.OwnedWindow = new IntPtr(42);

        var result = PointCommands.Resolve(_state, UiaElement(42, 7).Element, 1, 2, _ => (IntPtr.Zero, ""));

        Assert.Equal(new PointCommands.ElementAtPointResult("42.7", null, null), result);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public void Focused_NoProviderAttached_SkipsTheWindowWalk() =>
        Assert.Equal("42.7", FindCommands.ResolveFocused(new SessionState(), UiaElement(42, 7).Element, NoWalk));

    [Fact]
    public void Focused_ProviderOwnsTheWindow_ItsElementWins()
    {
        _fake.OwnedWindow = new IntPtr(42);

        Assert.Equal("fake:focused", FindCommands.ResolveFocused(_state, UiaElement(42, 7).Element, Window42));
        Assert.Empty(_state.ElementTable);
    }

    [Fact]
    public void Focused_WindowNotOwned_SavesTheUiaElement()
    {
        Assert.Equal("42.7", FindCommands.ResolveFocused(_state, UiaElement(42, 7).Element, Window42));
        Assert.True(_state.ElementTable.ContainsKey("42.7"));
    }

    [Fact]
    public void Focused_NoTopLevelWindow_SavesTheUiaElement()
    {
        _fake.OwnedWindow = new IntPtr(42);

        Assert.Equal("42.7", FindCommands.ResolveFocused(_state, UiaElement(42, 7).Element, _ => (IntPtr.Zero, "")));
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public void Focused_NothingFocused_IsNoSuchElement() =>
        Assert.Throws<KeyNotFoundException>(() => FindCommands.ResolveFocused(_state, null, NoWalk));

    /// <summary>
    /// Records every call. Overrides only <see cref="ITreeProvider.Collapse"/>,
    /// <see cref="ITreeProvider.FindItemInContainer"/>, <see cref="ITreeProvider.ElementAtPoint"/> and
    /// <see cref="ITreeProvider.GetFocusedElement"/> among the optional capabilities, so
    /// the rest exercise the SDK default bodies.
    /// </summary>
    private sealed class FakeTreeProvider : ITreeProvider
    {
        public List<string> Calls { get; } = new();

        private object? Record(string op, string id, object? result = null)
        {
            Calls.Add($"{op}:{id}");
            return result;
        }

        public string Name => "fake";
        public IReadOnlyList<string> ElementIdPrefixes { get; } = ["fake:"];
        public bool OwnsElementId(string elementId) => elementId.StartsWith("fake:", StringComparison.Ordinal);
        public Exception? IsAttachedThrows { get; set; }
        public bool IsAttached
        {
            get
            {
                if (IsAttachedThrows != null) throw IsAttachedThrows;
                return true;
            }
        }
        public IntPtr OwnedWindow { get; set; }
        public Exception? OwnsWindowThrows { get; set; }
        public bool OwnsWindow(IntPtr hwnd, string windowTitle) =>
            OwnsWindowThrows != null ? throw OwnsWindowThrows : OwnedWindow != IntPtr.Zero && hwnd == OwnedWindow;
        public string? GetWindowRootId(IntPtr hwnd, string windowTitle) => OwnsWindow(hwnd, windowTitle) ? "fake:window" : null;
        public bool AutoRouteStandardFind => false;
        public bool AutoSwapsPageSource => OwnedWindow != IntPtr.Zero;

        public string? FindFirst(string rootElementId, ConditionDto condition, string scope) => null;
        public IReadOnlyList<string> FindAll(string rootElementId, ConditionDto condition, string scope) => [];
        public object? EvaluateXPath(string rootElementId, string expression, bool multiple) => null;

        public object? GetProperty(string elementId, string propertyName) => Record(nameof(GetProperty), elementId, "");
        public string GetText(string elementId) => (string)Record(nameof(GetText), elementId, $"text-of-{elementId}")!;
        public string GetTagName(string elementId) => (string)Record(nameof(GetTagName), elementId, "Button")!;
        public object GetRect(string elementId) =>
            Record(nameof(GetRect), elementId, new { x = 0.0, y = 0.0, width = 1.0, height = 1.0 })!;
        public string GetToggleState(string elementId) => (string)Record(nameof(GetToggleState), elementId, "Off")!;
        public bool IsSelected(string elementId) => (bool)Record(nameof(IsSelected), elementId, false)!;
        public bool IsAlive(string elementId) => true;

        public void Invoke(string elementId) => Record(nameof(Invoke), elementId);
        public void SetValue(string elementId, string value) => Record(nameof(SetValue), elementId);
        public void Select(string elementId) => Record(nameof(Select), elementId);
        public void RequestFocus(string elementId) => Record(nameof(RequestFocus), elementId);
        public void Expand(string elementId) => Record(nameof(Expand), elementId);
        public void Collapse(string elementId) => Record(nameof(Collapse), elementId);
        public string? FindItemInContainer(string containerId, string name) =>
            (string?)Record(nameof(FindItemInContainer), containerId, $"fake:item:{name}");
        /// <summary>When set, ElementAtPoint and GetFocusedElement throw it after recording the call.</summary>
        public Exception? WindowQueryThrows { get; set; }
        /// <summary>When true, ElementAtPoint and GetFocusedElement answer with an id outside this provider's prefix.</summary>
        public bool ForeignAnswer { get; set; }
        public string? ElementAtPoint(IntPtr hwnd, string windowTitle, int x, int y)
        {
            Record(nameof(ElementAtPoint), $"{hwnd}@{x},{y}");
            return WindowQueryThrows != null ? throw WindowQueryThrows : ForeignAnswer ? "42.7" : $"fake:at:{x},{y}";
        }
        public string? GetFocusedElement(IntPtr hwnd, string windowTitle)
        {
            Record(nameof(GetFocusedElement), hwnd.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return WindowQueryThrows != null ? throw WindowQueryThrows : ForeignAnswer ? "42.7" : "fake:focused";
        }

        public void BuildPageSourceXml(string rootElementId, XmlDocument doc, XmlElement? parent)
        {
            Record(nameof(BuildPageSourceXml), rootElementId);
            var root = doc.CreateElement("Panel");
            root.SetAttribute("RuntimeId", rootElementId);
            doc.AppendChild(root);
        }

        public void Dispose() { }
    }

    /// <summary>Implements only the required members: every optional capability is the SDK default.</summary>
    private sealed class MinimalTreeProvider : ITreeProvider
    {
        public string Name => "min";
        public IReadOnlyList<string> ElementIdPrefixes { get; } = ["min:"];
        public bool OwnsElementId(string elementId) => elementId.StartsWith("min:", StringComparison.Ordinal);
        public bool IsAttached => true;
        public IntPtr OwnedWindow { get; init; }
        public bool OwnsWindow(IntPtr hwnd, string windowTitle) => OwnedWindow != IntPtr.Zero && hwnd == OwnedWindow;
        public string? GetWindowRootId(IntPtr hwnd, string windowTitle) => null;
        public bool AutoRouteStandardFind => false;
        public bool AutoSwapsPageSource => false;
        public string? FindFirst(string rootElementId, ConditionDto condition, string scope) => null;
        public IReadOnlyList<string> FindAll(string rootElementId, ConditionDto condition, string scope) => [];
        public object? EvaluateXPath(string rootElementId, string expression, bool multiple) => null;
        public object? GetProperty(string elementId, string propertyName) => null;
        public string GetText(string elementId) => "";
        public string GetTagName(string elementId) => "";
        public object GetRect(string elementId) => new { x = 0.0, y = 0.0, width = 0.0, height = 0.0 };
        public string GetToggleState(string elementId) => "Off";
        public bool IsSelected(string elementId) => false;
        public bool IsAlive(string elementId) => true;
        public void Invoke(string elementId) { }
        public void SetValue(string elementId, string value) { }
        public void Select(string elementId) { }
        public void RequestFocus(string elementId) { }
        public void Expand(string elementId) { }
        public void BuildPageSourceXml(string rootElementId, XmlDocument doc, XmlElement? parent) { }
        public void Dispose() { }
    }
}
