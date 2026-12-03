using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WincoreServer.Diagnostics;

internal static class ProcessIntegrity
{
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int TokenQuery = 0x0008;
    private const int TokenIntegrityLevel = 25;

    private static readonly Lazy<int?> ServerLevel = new(() => ReadLevel(Environment.ProcessId));

    internal static string? WarningForWindow(IntPtr handle)
    {
        if (handle == IntPtr.Zero || handle == GetDesktopWindow() ||
            GetWindowThreadProcessId(handle, out var pid) == 0)
        {
            return null;
        }
        return Compare(pid, ServerLevel.Value, ReadLevel(pid));
    }

    internal static string? Compare(int pid, int? server, int? target) =>
        target > server
            ? $"Target process {pid} runs at a higher Windows integrity level than WincoreServer. " +
              "Windows UIPI can block input and UI Automation actions. Run the target and Appium at the same integrity level."
            : null;

    internal static int? ReadLevel(int pid)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process.IsInvalid || !OpenProcessToken(process, TokenQuery, out var token))
        {
            return null;
        }
        using (token)
        {
            GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out var size);
            if (size <= 0) return null;

            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out _)) return null;

                // TOKEN_MANDATORY_LABEL starts with the SID pointer. Its last
                // subauthority is the relative ID Windows uses to order integrity levels.
                var sid = Marshal.ReadIntPtr(buffer);
                var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                return count == 0 ? null : Marshal.ReadInt32(GetSidSubAuthority(sid, count - 1));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(SafeProcessHandle process, int access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, IntPtr buffer, int length, out int returnLength);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr sid, int index);
}
