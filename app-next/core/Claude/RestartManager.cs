using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Switcher.Core;

public sealed record FileHolder(int Pid, string Name);

/// <summary>Which processes hold a file, through the Restart Manager. Only asks: RmShutdown is deliberately not declared.</summary>
public static class RestartManager
{
    private const int ErrorMoreData = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess
    {
        public int ProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME StartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint SessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint files, string[] fileNames, uint apps, UniqueProcess[]? appList, uint services, string[]? serviceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[]? info, ref uint rebootReasons);

    public static List<FileHolder> WhoHolds(string file)
    {
        var key = new StringBuilder(64);
        Check(RmStartSession(out var session, 0, key));
        try
        {
            Check(RmRegisterResources(session, 1, [file], 0, null, 0, null));
            uint count = 0, reasons = 0;
            ProcessInfo[]? info = null;
            int result;
            // the list can grow between the two calls: ask again with the size it reports
            do
            {
                result = RmGetList(session, out var needed, ref count, info, ref reasons);
                if (result == ErrorMoreData) { info = new ProcessInfo[needed]; count = needed; }
            } while (result == ErrorMoreData);
            Check(result);
            return info is null ? [] : info.Take((int)count).Select(i => new FileHolder(i.Process.ProcessId, i.AppName)).ToList();
        }
        finally { _ = RmEndSession(session); }
    }

    private static void Check(int result)
    {
        if (result != 0) throw new Win32Exception(result);
    }
}
