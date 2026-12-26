using System.Diagnostics;
using System.Text.Json;
using WincoreServer.Commands;
using WincoreServer.State;
using Xunit;

namespace WincoreServer.Tests;

/// <summary>
/// <see cref="ProcessCommands"/> against real child processes. None of them shows a window.
/// </summary>
public class ProcessCommandsTests
{
    // More than a pipe can buffer, so the script blocks until the server reads it.
    private const int MoreThanAPipeHolds = 64 * 1024;

    private readonly SessionState _state = new();

    private static JsonElement Params(object parameters) => JsonSerializer.SerializeToElement(parameters);

    /// <summary>Runs a script, failing instead of blocking the test run if it never returns.</summary>
    private Task<object?> RunScript(object parameters) =>
        Task.Run(() => ProcessCommands.ExecutePowerShellScript(_state, Params(parameters)))
            .WaitAsync(TimeSpan.FromSeconds(30));

    private static Process StartChild() => Process.Start(
        new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 60 127.0.0.1")
        {
            UseShellExecute = false, CreateNoWindow = true
        })!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Script_ReturnsItsTrimmedOutput(bool isolated) =>
        Assert.Equal("hello", await RunScript(new { script = "'  hello  '", isolated }));

    [Fact]
    public async Task Script_RunsInTheWorkingDirectory()
    {
        var output = await RunScript(new { script = "(Get-Location).Path", workingDir = Environment.SystemDirectory });

        Assert.Equal(Environment.SystemDirectory, (string?)output, ignoreCase: true);
    }

    [Fact]
    public async Task Script_WithErrorOutput_FailsWithIt()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => RunScript(new { script = "'ignored'; [Console]::Error.Write('went wrong')" }));

        Assert.Equal("went wrong", error.Message);
    }

    [Fact]
    public async Task Script_WithMoreErrorOutputThanAPipeHolds_FailsWithAllOfIt()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => RunScript(new { script = $"[Console]::Error.Write('e' * {MoreThanAPipeHolds})" }));

        Assert.Equal(MoreThanAPipeHolds, error.Message.Length);
    }

    [Fact]
    public async Task Script_WithMoreOutputThanAPipeHolds_ReturnsAllOfIt()
    {
        var output = await RunScript(new { script = $"[Console]::Out.Write('o' * {MoreThanAPipeHolds})" });

        Assert.Equal(MoreThanAPipeHolds, ((string?)output)?.Length);
    }

    [Fact]
    public void StartProcess_RemembersTheStartedProcess()
    {
        // Without arguments rundll32 exits right away and shows nothing.
        var path = Path.Combine(Environment.SystemDirectory, "rundll32.exe");

        var pid = ProcessCommands.StartProcess(_state, Params(new { path }));

        Assert.NotNull(pid);
        Assert.Equal(pid, _state.LastStartedProcessId);
    }

    [Fact]
    public void RunningChild_IsFoundByParentAndName_UntilItIsStopped()
    {
        using var child = StartChild();
        try
        {
            Assert.Contains(child.Id, ChildrenOfThisProcess());
            Assert.Contains(child.Id, (int[])ProcessCommands.GetProcessIds(_state, Params(new { processName = "ping" }))!);

            ProcessCommands.StopProcess(_state, Params(new { pid = child.Id }));

            Assert.True(child.WaitForExit(10_000));
            Assert.DoesNotContain(child.Id, ChildrenOfThisProcess());
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    [Fact]
    public void StopProcess_IgnoresAProcessThatAlreadyExited()
    {
        using var child = StartChild();
        child.Kill();
        Assert.True(child.WaitForExit(10_000));

        Assert.Null(ProcessCommands.StopProcess(_state, Params(new { pid = child.Id })));
    }

    [Fact]
    public void GetProcessIds_ReturnsNothing_ForAnUnknownName() =>
        Assert.Empty((int[])ProcessCommands.GetProcessIds(_state, Params(new { processName = $"{Guid.NewGuid():N}" }))!);

    private int[] ChildrenOfThisProcess() =>
        (int[])ProcessCommands.GetChildProcessIds(_state, Params(new { parentPid = Environment.ProcessId }))!;
}
