using System.Diagnostics;
using System.Text.Json;
using System.Windows.Forms;
using WincoreServer.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace WincoreServer.Tests;

public class IntegrityAttachTests(ITestOutputHelper output)
{
    private sealed class BuiltServerFactAttribute : FactAttribute
    {
        public BuiltServerFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINCORE_TEST_SERVER_EXE")))
                Skip = "Set WINCORE_TEST_SERVER_EXE to the built Windows server to run the cross-integrity attach.";
        }
    }

    [BuiltServerFact]
    public void LowerIntegrityServerWarnsOnRealWindowAttach()
    {
        var target = ProcessIntegrity.ReadTarget(Environment.ProcessId).Level;
        Assert.True(target is 0x2000 or 0x3000, $"Expected a Medium or High fixture process, got {target:X}.");
        var clientLevel = target == 0x3000 ? 0x2000 : 0x1000;
        var original = Environment.GetEnvironmentVariable("WINCORE_TEST_SERVER_EXE")!;
        var copy = Path.Combine(Path.GetDirectoryName(original)!, $"WincoreIntegrityTest-{Guid.NewGuid():N}.exe");
        var window = new NativeWindow();
        try
        {
            // A hidden, test-owned window. Only the disposable copy of the server is lowered.
            window.CreateHandle(new CreateParams { ClassName = "STATIC", Caption = "WinCore integrity test" });
            File.Copy(original, copy);
            var label = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "icacls.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { copy, "/setintegritylevel", clientLevel == 0x2000 ? "Medium" : "Low" }
            };
            using (var setLabel = Process.Start(label)!)
            {
                Assert.True(setLabel.WaitForExit(10_000));
                Assert.Equal(0, setLabel.ExitCode);
            }
            using var server = Process.Start(new ProcessStartInfo(copy)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
            })!;
            try
            {
                Assert.Equal(clientLevel, ProcessIntegrity.ReadTarget(server.Id).Level);
                string Attach(int id)
                {
                    server.StandardInput.WriteLine(JsonSerializer.Serialize(new
                    {
                        id, method = "setRootElementFromHandle", @params = new { handle = window.Handle.ToInt32() }
                    }));
                    var line = server.StandardOutput.ReadLineAsync();
                    var timeout = Stopwatch.StartNew();
                    while (!line.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(15))
                    {
                        Application.DoEvents(); // Serve UIA's requests on the window's owner thread.
                        Thread.Sleep(10);
                    }
                    Assert.True(line.IsCompleted, "Timed out waiting for WinCore to attach.");
                    return line.GetAwaiter().GetResult() ?? throw new EndOfStreamException("WinCore exited before replying.");
                }
                using var first = JsonDocument.Parse(Attach(1));
                Assert.False(first.RootElement.TryGetProperty("error", out var error), error.ToString());
                Assert.True(first.RootElement.TryGetProperty("result", out _));
                var warning = first.RootElement.GetProperty("warning").GetString();
                Assert.Contains($"process {Environment.ProcessId}", warning);
                output.WriteLine($"Server RID 0x{clientLevel:X}, target RID 0x{target:X}: {warning}");
                using var second = JsonDocument.Parse(Attach(2));
                Assert.True(second.RootElement.TryGetProperty("result", out _));
                Assert.False(second.RootElement.TryGetProperty("warning", out _));
            }
            finally
            {
                server.StandardInput.Close();
                if (!server.WaitForExit(5_000)) { server.Kill(); server.WaitForExit(); }
            }
        }
        finally
        {
            window.DestroyHandle();
            File.Delete(copy);
        }
    }
}
