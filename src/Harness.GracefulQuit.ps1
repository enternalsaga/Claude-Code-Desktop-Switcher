# Harness.GracefulQuit.ps1 - stops an app the way Windows does before an update, so it can save what it was doing. The Restart
# Manager (without the force flag) sends WM_QUERYENDSESSION / WM_ENDSESSION with ENDSESSION_CLOSEAPP; Claude Desktop answers
# that with its normal quit and resumes its working Code sessions on the next start. A forced kill looks like a crash to it.
# The forced kill stays as the fallback. ASCII only.

# Loads the Restart Manager calls once. $false when they cannot be compiled.
function Initialize-GracefulQuitType {
    if ('HarnessQuit.RestartManager' -as [type]) { return $true }
    try {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace HarnessQuit {
    public static class RestartManager {
        [StructLayout(LayoutKind.Sequential)]
        struct RM_UNIQUE_PROCESS { public int dwProcessId; public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime; }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, StringBuilder key);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint nFiles, string[] files, uint nApps, [In] RM_UNIQUE_PROCESS[] apps, uint nServices, string[] services);
        [DllImport("rstrtmgr.dll")] static extern int RmShutdown(uint session, uint flags, IntPtr status);
        [DllImport("rstrtmgr.dll")] static extern int RmCancelCurrentTask(uint session);
        [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessTimes(IntPtr process, out System.Runtime.InteropServices.ComTypes.FILETIME created, out System.Runtime.InteropServices.ComTypes.FILETIME exited, out System.Runtime.InteropServices.ComTypes.FILETIME kernel, out System.Runtime.InteropServices.ComTypes.FILETIME user);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

        // 0 = the Restart Manager says the application closed; anything else is its (or Windows') error code.
        public static int Shutdown(int pid, int timeoutMs) {
            RM_UNIQUE_PROCESS app = new RM_UNIQUE_PROCESS();
            app.dwProcessId = pid;
            IntPtr process = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (process == IntPtr.Zero) return Marshal.GetLastWin32Error();
            try {
                System.Runtime.InteropServices.ComTypes.FILETIME exited, kernel, user;
                if (!GetProcessTimes(process, out app.ProcessStartTime, out exited, out kernel, out user)) return Marshal.GetLastWin32Error();
            } finally { CloseHandle(process); }
            uint session;
            int rc = RmStartSession(out session, 0, new StringBuilder(64));
            if (rc != 0) return rc;
            try {
                rc = RmRegisterResources(session, 0, null, 1, new RM_UNIQUE_PROCESS[] { app }, 0, null);
                if (rc != 0) return rc;
                // RmShutdown blocks for as long as Windows likes, so it runs on its own thread with our time limit.
                int result = 1460;   // ERROR_TIMEOUT
                Thread worker = new Thread(delegate() { result = RmShutdown(session, 0, IntPtr.Zero); });
                worker.IsBackground = true;
                worker.Start();
                if (!worker.Join(timeoutMs)) { RmCancelCurrentTask(session); worker.Join(3000); }
                return result;
            } finally { RmEndSession(session); }
        }
    }
}
'@
        return $true
    } catch { return $false }
}

# The processes started by this one, and by those, as Process objects (they keep their identity if a number is reused).
function Get-ProcessDescendants {
    param([Parameter(Mandatory)][int]$ProcessId)
    $found = @()
    try {
        $kids = @{}
        foreach ($p in @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId)) {
            $parent = [int]$p.ParentProcessId
            if (-not $kids.ContainsKey($parent)) { $kids[$parent] = New-Object Collections.Generic.List[int] }
            $kids[$parent].Add([int]$p.ProcessId)
        }
        $queue = New-Object Collections.Generic.Queue[int]; $queue.Enqueue($ProcessId); $seen = @{ $ProcessId = $true }
        while ($queue.Count) {
            $n = $queue.Dequeue()
            foreach ($c in @($kids[$n])) {
                if ($null -eq $c -or $seen.ContainsKey($c)) { continue }
                $seen[$c] = $true; $queue.Enqueue($c)
                $proc = Get-Process -Id $c -ErrorAction SilentlyContinue
                if ($proc) { $found += $proc }
            }
        }
    } catch { }
    return @($found)
}

function Test-ProcessAlive {
    param($Process)
    try { $Process.Refresh(); return (-not $Process.HasExited) } catch { return [bool](Get-Process -Id $Process.Id -ErrorAction SilentlyContinue) }
}

# Asks the process to quit through the Restart Manager and waits for it and its children. Returns 'graceful' (it quit by
# itself; children it left behind are ended), 'forced' (it had to be killed) or 'failed' (it is still running). Never throws.
# -ExpectedName: the process name (no .exe) the PID must have. A number that now belongs to another program is left alone and
# the answer is 'failed'. Without it there is no check.
# -Rm (id, seconds -> error code) and -Kill (id) are replaced by tests.
function Stop-ProcessGracefully {
    param(
        [Parameter(Mandatory)][int]$ProcessId, [int]$TimeoutSec = 15, [string]$ExpectedName,
        [scriptblock]$Rm = { param($id, $sec) if (-not (Initialize-GracefulQuitType)) { return -1 }; return [HarnessQuit.RestartManager]::Shutdown($id, $sec * 1000) },
        [scriptblock]$Kill = { param($id) & taskkill.exe /PID $id /T /F 2>$null | Out-Null }
    )
    $ErrorActionPreference = 'Continue'   # taskkill writes to stderr for a process that is already gone
    try {
        $main = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
        if (-not $main) { return 'graceful' }
        if ($ExpectedName -and $main.ProcessName -ne $ExpectedName) { return 'failed' }   # -ne ignores case
        $children = @(Get-ProcessDescendants -ProcessId $ProcessId)
        $deadline = (Get-Date).AddSeconds($TimeoutSec)
        $code = -1
        try { $code = [int](& $Rm $ProcessId $TimeoutSec) } catch { }
        if ($code -eq 0) {
            while ((Get-Date) -lt $deadline -and @(@($main) + $children | Where-Object { Test-ProcessAlive $_ }).Count) { Start-Sleep -Milliseconds 200 }
        }
        if (-not (Test-ProcessAlive $main)) {
            foreach ($c in $children) { if (Test-ProcessAlive $c) { try { & $Kill $c.Id } catch { } } }
            return 'graceful'
        }
        try { & $Kill $ProcessId } catch { }
        $until = (Get-Date).AddSeconds(3)
        while ((Get-Date) -lt $until -and (Test-ProcessAlive $main)) { Start-Sleep -Milliseconds 100 }
        if (Test-ProcessAlive $main) { return 'failed' }
        return 'forced'
    } catch { return 'failed' }
}
