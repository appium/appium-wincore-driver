using System.Runtime.InteropServices;
using WincoreServer.Diagnostics;
using WincoreServer.Server;
using Xunit;

namespace WincoreServer.Tests;

public class ProcessIntegrityTests
{
    [Fact]
    public void ReadsTheRunningTestProcessAndIgnoresUnavailableTargets()
    {
        Assert.NotNull(ProcessIntegrity.ReadLevel(Environment.ProcessId));
        Assert.Null(ProcessIntegrity.ReadLevel(0));
        Assert.Null(ProcessIntegrity.WarningForWindow(IntPtr.Zero));
        Assert.Null(ProcessIntegrity.WarningForWindow(new IntPtr(-1)));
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
        var warning = ProcessIntegrity.Compare(1234, server, target);

        Assert.Equal(expected, warning != null);
        if (expected) Assert.Contains("1234", warning);
    }

    [Fact]
    public void ExplainsAccessDeniedOnlyWhenTheIntegrityMismatchIsKnown()
    {
        var warning = ProcessIntegrity.Compare(1234, 0x2000, 0x3000);
        var comError = new COMException("Access is denied.", unchecked((int)0x80070005));
        var managedError = new UnauthorizedAccessException("UIA provider denied access.");
        var unrelatedError = new InvalidOperationException("Provider returned no element.");

        Assert.Contains(warning!, JsonRpcServer.ErrorMessage(comError, warning, elementCommand: true));
        Assert.Contains(warning!, JsonRpcServer.ErrorMessage(managedError, warning, elementCommand: true));
        Assert.Equal(comError.Message, JsonRpcServer.ErrorMessage(comError, null, elementCommand: true));
        Assert.Equal(managedError.Message, JsonRpcServer.ErrorMessage(managedError, warning, elementCommand: false));
        Assert.Equal(unrelatedError.Message, JsonRpcServer.ErrorMessage(unrelatedError, warning, elementCommand: true));
    }
}
