using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Switcher.Core;

/// <summary>Everything that starts or shows Claude. Tests replace it, so no test ever launches the real app.</summary>
public interface IClaudeShell
{
    /// <summary>Starts the executable with these extra variables and returns its PID. Throws when it cannot be started.</summary>
    int Start(string exe, string argLine, IReadOnlyDictionary<string, string> environment);

    /// <summary>Starts a Store app through Windows' activation and returns its PID. Throws when that fails.</summary>
    int Activate(string appUserModelId, string argLine);

    /// <summary>Starts a Store app from the apps folder, which keeps its package identity.</summary>
    void OpenAppsFolder(string appUserModelId);

    /// <summary>Brings the process's window forward. False when it has none (hidden to the tray, or gone).</summary>
    bool ShowWindow(int pid);

    /// <summary>Which of these processes had its window used most recently, or 0 (Get-FrontmostPid).</summary>
    int FrontmostPid(IReadOnlyList<int> processIds);
}

public sealed class WindowsClaudeShell : IClaudeShell
{
    public int Start(string exe, string argLine, IReadOnlyDictionary<string, string> environment)
    {
        var info = new ProcessStartInfo(exe, argLine) { UseShellExecute = false };
        foreach (var (name, value) in environment)
        {
            if (value.Length == 0) info.Environment.Remove(name);
            else info.Environment[name] = value;
        }
        using var process = Process.Start(info) ?? throw new Win32Exception("no process was started");
        return process.Id;
    }

    public int Activate(string appUserModelId, string argLine)
    {
        var manager = (IApplicationActivationManager)new ApplicationActivationManager();
        try
        {
            // 0x2 = AO_NOERRORUI: the failure comes back here instead of in a Windows dialog
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(appUserModelId, argLine, 0x2, out var pid));
            return (int)pid;
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    public void OpenAppsFolder(string appUserModelId)
    {
        using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{appUserModelId}") { UseShellExecute = false });
    }

    public bool ShowWindow(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var window = process.MainWindowHandle;
            if (window == 0) return false;
            if (IsIconic(window)) ShowWindow(window, 9); // SW_RESTORE
            SetForegroundWindow(window);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }

    // top-level windows come front to back. The browser is in front while a sign-in completes, so the foreground window will not do
    public int FrontmostPid(IReadOnlyList<int> processIds)
    {
        if (processIds.Count == 0) return 0;
        var window = GetTopWindow(0);
        for (var i = 0; i < 10000 && window != 0; i++)
        {
            if (IsWindowVisible(window) && GetWindow(window, 4 /* GW_OWNER */) == 0 && GetWindowTextLength(window) > 0)
            {
                _ = GetWindowThreadProcessId(window, out var owner);
                if (processIds.Contains((int)owner)) return (int)owner;
            }
            window = GetWindow(window, 2); // GW_HWNDNEXT
        }
        return 0;
    }

    [DllImport("user32.dll")] private static extern nint GetTopWindow(nint parent);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ApplicationActivationManager { }
}
