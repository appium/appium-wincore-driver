using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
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

    [Fact]
    public void DeniedTokenQueriesAreReportedAsPossibleElevation()
    {
        var warning = ProcessIntegrity.Compare(1234, 0x2000, false, null, true);
        Assert.Contains("1234", warning);
        Assert.Contains("may be elevated", warning);
        Assert.Null(ProcessIntegrity.Compare(1234, 0x3000, false, null, true));
        Assert.Null(ProcessIntegrity.Compare(1234, 0x2000, false, null, false));
        Assert.Null(ProcessIntegrity.Compare(1234, null, false, null, true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void SkipsWarningsWhenUIAccessIsSetOrUnknown(bool? uiAccess)
    {
        Assert.Null(ProcessIntegrity.Compare(1234, 0x2000, uiAccess, 0x3000, false));
        Assert.Null(ProcessIntegrity.Compare(1234, 0x2000, uiAccess, null, true));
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
        state.SetRootIntegrityWarning("first");
        state.SetRootIntegrityWarning("first");
        Assert.Equal("first", state.TakeIntegrityWarning());
        Assert.Null(state.TakeIntegrityWarning());
        Assert.Equal("first", state.RootIntegrityWarning);
        state.SetRoot(null);
        state.SetRootIntegrityWarning("second");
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
        state.SetRootIntegrityWarning("previous root is elevated");

        state.SetRoot(child.Element);
        Assert.True(processIdRead);
        Assert.Null(state.RootIntegrityWarning);

        child.Fake.Members["get_CurrentProcessId"] = _ => throw new COMException("stale element");
        state.SetRoot(child.Element);
        Assert.Same(child.Element, state.RootElement);
        Assert.Null(state.RootIntegrityWarning);
    }

    [Fact]
    public void UsesTheActualElementOrSearchContextWhenExplainingAnError()
    {
        var state = new SessionState();
        state.SetRootIntegrityWarning("root is elevated");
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
        Assert.Equal(denied.Message, Message("findElementFocused"));
        Assert.Equal(denied.Message, Message("getClipboardText"));
        Assert.Equal("unrelated", Message("findElement", error: new InvalidOperationException("unrelated")));

        var element = new FakeElement();
        element.Fake.Members["get_CurrentProcessId"] = _ => Environment.ProcessId;
        state.ElementTable["other-process"] = element.Element;
        Assert.Equal(denied.Message, Message("expandElement", new { elementId = "other-process" }));
        Assert.Equal(denied.Message, Message("findElements", new { contextElementId = "other-process" }));
        Assert.Equal(denied.Message, Message("evaluateXPath", new { contextElementId = "other-process" }));
        Assert.Equal(denied.Message, Message("expandElement", new { elementId = "unknown" }));
        element.Fake.Members["get_CurrentProcessId"] = _ => throw new COMException("stale element");
        Assert.Equal(denied.Message, Message("expandElement", new { elementId = "other-process" }));
    }
}
