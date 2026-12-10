using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Switcher.Core;

/// <summary>
/// The Restart Manager without the force flag: the application gets WM_QUERYENDSESSION / WM_ENDSESSION with ENDSESSION_CLOSEAPP,
/// which Claude Desktop answers with its normal quit.
/// </summary>
internal static class RestartManagerShutdown
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int ProcessId;
        public FILETIME ProcessStartTime;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint files, string[]? fileNames, uint apps, [In] RmUniqueProcess[] processes, uint services, string[]? serviceNames);

    [DllImport("rstrtmgr.dll")] private static extern int RmShutdown(uint session, uint flags, IntPtr status);
    [DllImport("rstrtmgr.dll")] private static extern int RmCancelCurrentTask(uint session);
    [DllImport("rstrtmgr.dll")] private static extern int RmEndSession(uint session);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(IntPtr process, out FILETIME created, out FILETIME exited, out FILETIME kernel, out FILETIME user);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    /// <summary>0 when the application closed; otherwise the Restart Manager's or Windows' error code.</summary>
    public static int Shutdown(int pid, TimeSpan timeout)
    {
        var app = new RmUniqueProcess { ProcessId = pid };
        var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == IntPtr.Zero) return Marshal.GetLastWin32Error();
        try
        {
            if (!GetProcessTimes(process, out app.ProcessStartTime, out _, out _, out _)) return Marshal.GetLastWin32Error();
        }
        finally { CloseHandle(process); }

        var rc = RmStartSession(out var session, 0, new StringBuilder(64));
        if (rc != 0) return rc;
        try
        {
            rc = RmRegisterResources(session, 0, null, 1, [app], 0, null);
            if (rc != 0) return rc;
            // RmShutdown blocks for as long as Windows likes, so it runs on its own thread with our time limit
            var result = 1460; // ERROR_TIMEOUT
            var worker = new Thread(() => result = RmShutdown(session, 0, IntPtr.Zero)) { IsBackground = true };
            worker.Start();
            if (!worker.Join(timeout))
            {
                _ = RmCancelCurrentTask(session);
                worker.Join(TimeSpan.FromSeconds(3));
            }
            return result;
        }
        finally { _ = RmEndSession(session); }
    }
}
