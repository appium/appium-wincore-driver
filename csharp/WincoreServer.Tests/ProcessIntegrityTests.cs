using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using WincoreServer.Commands;
using WincoreServer.Diagnostics;
using WincoreServer.Protocol;
using WincoreServer.Server;
using WincoreServer.State;
using Xunit;

namespace WincoreServer.Tests;

public class ProcessIntegrityTests
{
    [Fact]
    public void ReadsTheRunningTestProcessAndIgnoresUnavailableTargets()
    {
        Assert.NotNull(ProcessIntegrity.ReadTarget(Environment.ProcessId).Level);
        Assert.Null(ProcessIntegrity.WarningForProcess(Environment.ProcessId));
        Assert.Null(ProcessIntegrity.WarningForProcess(0));
        Assert.Null(ProcessIntegrity.WarningForRoot(null, IntPtr.Zero));
        Assert.Null(ProcessIntegrity.WarningForRoot(null, new IntPtr(-1)));
    }

    [Theory]
    [InlineData(0x2000, 0x3000, true)]
    [InlineData(0x1000, 0x2000, true)]
    [InlineData(0x3000, 0x2000, false)]
    [InlineData(0x2000, 0x2000, false)]
    [InlineData(null, 0x3000, false)]
    [InlineData(0x2000, null, false)]
    public void WarnsOnlyForKnownHigherIntegrityTargets(int? server, int? target, bool expected)
    {
        var warning = ProcessIntegrity.Compare(1234, server, false, target, false);

        Assert.Equal(expected, warning != null);
        if (expected) Assert.Contains("1234", warning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeniedTokenQueriesReportAnUnknownLevel(bool uiAccess)
    {
        var warning = ProcessIntegrity.Compare(1234, 0x2000, uiAccess, null, true);
        Assert.Contains("1234", warning);
        Assert.Contains("may be elevated", warning);
        Assert.Contains("another account", warning);
        Assert.DoesNotContain("Run the target and Appium", warning);
        Assert.Null(ProcessIntegrity.Compare(1234, 0x3000, uiAccess, null, true));
        Assert.Null(ProcessIntegrity.Compare(1234, 0x2000, uiAccess, null, false));
        Assert.Null(ProcessIntegrity.Compare(1234, null, uiAccess, null, true));
    }

    [Theory]
    [InlineData(0x2100, 0x3000, true)]
    [InlineData(0x3000, 0x4000, true)]
    [InlineData(0x3000, 0x3000, false)]
    [InlineData(0x2000, 0x2100, false)]
    public void UIAccessWarnsForHighOrSystemTargetsAboveTheServer(int server, int target, bool expected)
    {
        Assert.Equal(expected, ProcessIntegrity.Compare(1234, server, true, target, false) != null);
    }

    [Fact]
    public void SkipsWarningsWhenUIAccessIsUnknown()
    {
        Assert.Null(ProcessIntegrity.Compare(1234, 0x2000, null, 0x3000, false));
        Assert.Null(ProcessIntegrity.Compare(1234, 0x2000, null, null, true));
    }

    [Fact]
    public void RecognizesWrappedAccessDeniedWithoutChangingUnrelatedErrors()
    {
        Assert.True(JsonRpcServer.IsAccessDenied(new COMException("provider", unchecked((int)0x80070005))));
        Assert.True(JsonRpcServer.IsAccessDenied(new InvalidOperationException("outer", new UnauthorizedAccessException())));
        Assert.True(JsonRpcServer.IsAccessDenied(new AggregateException(new Exception(), new Win32Exception(5))));
        Assert.False(JsonRpcServer.IsAccessDenied(new InvalidOperationException("outer", new Win32Exception(6))));
    }

    [Fact]
    public void AChangedRootWarningCanBeDrainedOnceAndClearsWhenTheRootChanges()
    {
        var state = new SessionState();
        var root = new FakeElement().Element;
        state.SetRoot(root, IntPtr.Zero, "first");
        Assert.Equal("first", state.TakeIntegrityWarning());
        state.SetRoot(root, IntPtr.Zero, "first");
        Assert.Null(state.TakeIntegrityWarning());
        Assert.Equal("first", state.RootIntegrityWarning);
        state.SetRoot(root, IntPtr.Zero, "second");
        state.SetRoot(null);
        Assert.Null(state.RootIntegrityWarning);
        Assert.Null(state.TakeIntegrityWarning());
        state.SetRoot(root, IntPtr.Zero, "second");
        Assert.Equal("second", state.TakeIntegrityWarning());
    }

    [Fact]
    public void HandlelessRootChecksItsOwnProcessAndToleratesAStaleElement()
    {
        var child = new FakeElement();
        child.Fake.Members["get_CurrentNativeWindowHandle"] = _ => IntPtr.Zero;
        var processIdRead = false;
        child.Fake.Members["get_CurrentProcessId"] = _ =>
        {
            processIdRead = true;
            return Environment.ProcessId;
        };
        var state = new SessionState();
        state.SetRoot(child.Element);
        Assert.False(processIdRead);
        state.SetRoot(child.Element, IntPtr.Zero, "previous root is elevated");

        SessionCommands.SetRootElementFromElementId(state, child.Element, default);
        Assert.True(processIdRead);
        Assert.Null(state.RootIntegrityWarning);

        child.Fake.Members["get_CurrentProcessId"] = _ => throw new COMException("stale element");
        SessionCommands.SetRootElementFromElementId(state, child.Element, default);
        Assert.Same(child.Element, state.RootElement);
        Assert.Null(state.RootIntegrityWarning);
    }

    [Fact]
    public void UsesTheActualElementOrSearchContextWhenExplainingAnError()
    {
        var state = new SessionState();
        state.SetRoot(new FakeElement().Element, IntPtr.Zero, "root is elevated");
        var dispatcher = new CommandDispatcher();
        var denied = new InvalidOperationException("provider", new Win32Exception(5));
        string Message(string method, object? parameters = null, Exception? error = null) =>
            JsonRpcServer.ErrorMessage(error ?? denied, new Request
            {
                Method = method, Params = JsonSerializer.SerializeToElement(parameters)
            }, state, dispatcher);

        Assert.Contains("Search context: root is elevated", Message("findElement"));
        Assert.Contains("Search context: root is elevated", Message("findElements"));
        Assert.Contains("Search context: root is elevated", Message("evaluateXPath"));
        Assert.Contains("Search context: root is elevated", Message("EvaluateXPath", new { contextElementId = (string?)null }));
        Assert.Equal(denied.Message, Message("findElements", new { contextElementId = "unknown" }));
        Assert.Equal(denied.Message, Message("findElementFocused"));
        Assert.Equal(denied.Message, Message("getClipboardText"));
        Assert.Equal("unrelated", Message("findElement", error: new InvalidOperationException("unrelated")));

        var element = new FakeElement();
        element.Fake.Members["get_CurrentProcessId"] = _ => Environment.ProcessId;
        state.ElementTable.Register("other-process", element.Element);
        Assert.Equal(denied.Message, Message("expandElement", new { elementId = "other-process" }));
        Assert.Equal(denied.Message, Message("findElements", new { contextElementId = "other-process" }));
        Assert.Equal(denied.Message, Message("evaluateXPath", new { contextElementId = "other-process" }));
        Assert.Equal(denied.Message, Message("expandElement", new { elementId = "unknown" }));
        element.Fake.Members["get_CurrentProcessId"] = _ => throw new COMException("stale element");
        Assert.Equal(denied.Message, Message("expandElement", new { elementId = "other-process" }));
    }
}
