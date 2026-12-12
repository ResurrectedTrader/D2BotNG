using System.Runtime.InteropServices;

namespace D2BotNG.LoadTest;

/// <summary>
/// Runs a load test on a desktop of its own, which nobody looks at.
/// </summary>
/// <remarks>
/// Hundreds of fake games mean thousands of hidden top-level windows, and the manager's window
/// sweeps enumerate them all. On the user's desktop they share its window and input handling with
/// everything the user is doing, and at 500 games typing stopped keeping up, whatever the process
/// priority. A separate desktop gives them their own. The driver re-runs itself there and
/// everything it starts (the games and the manager) inherits that desktop, so they all still see
/// each other's windows. The console stays shared, so output still appears where it was run.
/// </remarks>
internal static class HiddenDesktop
{
    public const string ChildFlag = "on-desktop";

    /// <summary>Re-runs this process on a new desktop and returns its exit code.</summary>
    public static int RunSelf()
    {
        var name = $"D2BotNG-LoadTest-{Environment.ProcessId}";
        var desktop = CreateDesktopW(name, 0, 0, 0, GENERIC_ALL, 0);
        if (desktop == 0) throw new InvalidOperationException($"CreateDesktop failed: {Marshal.GetLastWin32Error()}");
        try
        {
            var si = new STARTUPINFOW { cb = Marshal.SizeOf<STARTUPINFOW>(), lpDesktop = $@"WinSta0\{name}" };
            // Not Environment.CommandLine: under the apphost that names the .dll, not the .exe.
            var commandLine = string.Join(' ',
                Environment.GetCommandLineArgs().Skip(1).Prepend(Environment.ProcessPath!).Append($"--{ChildFlag}")
                    .Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
            if (!CreateProcessW(null, commandLine, 0, 0, false, 0, 0, null, ref si, out var pi))
                throw new InvalidOperationException($"CreateProcess failed: {Marshal.GetLastWin32Error()}");

            CloseHandle(pi.hThread);
            try
            {
                WaitForSingleObject(pi.hProcess, INFINITE);
                return GetExitCodeProcess(pi.hProcess, out var code) ? (int)code : 1;
            }
            finally
            {
                CloseHandle(pi.hProcess);
            }
        }
        finally
        {
            CloseDesktop(desktop);
        }
    }

    private const uint GENERIC_ALL = 0x10000000;
    private const uint INFINITE = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public nint hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateDesktopW(string name, nint device, nint devMode, uint flags, uint access, nint sa);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? application, string commandLine, nint processAttributes,
        nint threadAttributes, bool inheritHandles, uint flags, nint environment, string? currentDirectory,
        ref STARTUPINFOW startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(nint process, out uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
