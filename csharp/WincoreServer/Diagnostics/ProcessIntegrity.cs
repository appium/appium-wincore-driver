using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using WincoreServer.Uia3;

namespace WincoreServer.Diagnostics;

internal static class ProcessIntegrity
{
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int TokenQuery = 0x0008;
    private const int TokenIntegrityLevel = 25;
    private const int TokenUIAccess = 26;
    private const int HighIntegrity = 0x3000;
    private const int AccessDenied = 5;

    private static readonly Lazy<(int? Level, bool? UiAccess)> Server = new(() =>
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        var token = identity.AccessToken;
        bool? uiAccess = GetTokenDword(token, TokenUIAccess, out var value, sizeof(int), out _) ? value != 0 : null;
        return (ReadLevel(token), uiAccess);
    });

    internal static string? WarningForRoot(IUIAutomationElement? element, IntPtr handle)
    {
        try
        {
            if (handle == IntPtr.Zero)
                return element is null ? null : WarningForProcess(element.CurrentProcessId);
            if (handle == GetDesktopWindow() || GetWindowThreadProcessId(handle, out var pid) == 0)
                return null;
            return WarningForProcess(pid);
        }
        catch (Exception)
        {
            return null; // A diagnostic must never prevent attaching to a window.
        }
    }

    internal static string? WarningForProcess(int pid)
    {
        if (pid <= 0) return null;
        try
        {
            var (level, uiAccess) = Server.Value;
            if (!level.HasValue || uiAccess != false) return null;
            var target = ReadTarget(pid);
            return Compare(pid, level, uiAccess, target.Level, target.AccessDenied);
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static string? Compare(int pid, int? server, bool? uiAccess, int? target, bool accessDenied)
    {
        if (!server.HasValue || uiAccess != false) return null;
        string reason;
        if (target > server)
            reason = $"Target process {pid} runs at a higher Windows integrity level than WincoreServer.";
        else if (target is null && accessDenied && server < HighIntegrity)
            reason = $"Access to integrity information for target process {pid} was denied. The target may be elevated.";
        else
            return null;

        return $"{reason} Windows UIPI can block input and UI Automation actions. Run the target and Appium at the same integrity level.";
    }

    internal static (int? Level, bool AccessDenied) ReadTarget(int pid)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process.IsInvalid) return (null, Marshal.GetLastPInvokeError() == AccessDenied);
        if (!OpenProcessToken(process, TokenQuery, out var token))
            return (null, Marshal.GetLastPInvokeError() == AccessDenied);
        using (token) return (ReadLevel(token), false);
    }

    private static int? ReadLevel(SafeAccessTokenHandle token)
    {
        GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out var size);
        if (size <= 0) return null;

        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out _)) return null;

            // TOKEN_MANDATORY_LABEL points to a SID whose final subauthority is the integrity RID.
            var sid = Marshal.ReadIntPtr(buffer);
            if (sid == IntPtr.Zero || !IsValidSid(sid)) return null;
            var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return count == 0 ? null : Marshal.ReadInt32(GetSidSubAuthority(sid, count - 1));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, int access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, IntPtr buffer, int length, out int returnLength);

    [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation")]
    private static extern bool GetTokenDword(SafeAccessTokenHandle token, int kind, out int value, int length, out int returnLength);

    [DllImport("advapi32.dll")]
    private static extern bool IsValidSid(IntPtr sid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr sid, int index);
}
