using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Switcher.Core;

public sealed record StoppedProcess(int Pid, string Mode);

/// <summary>
/// A profile left stuck by a failed start (an update relaunch can leave Claude processes with no window). A profile in the tray
/// has no window either, so "stuck" is an answer only for a caller that has just tried to start it.
/// </summary>
public sealed class StaleProcesses(IProcessSource processes, Regex? desktopExe, Func<IReadOnlyList<int>, bool>? hasWindow = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly Func<IReadOnlyList<int>, bool> _hasWindow = hasWindow ?? VisibleWindows.Any;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    /// <summary>
    /// The root processes of this profile's Claude, only when none of its processes owns a visible window. When the process list
    /// or the window check fails the answer is empty: nothing is stopped on a guess.
    /// </summary>
    public List<ProcessInfo> Find(ProfileListItem profile)
    {
        try
        {
            var want = profile.Path.TrimEnd('\\');
            var mine = processes.Find("Claude.exe").Where(p =>
            {
                if (string.IsNullOrEmpty(p.CommandLine) || string.IsNullOrEmpty(p.ExecutablePath)) return false;
                if (desktopExe is not null && !desktopExe.IsMatch(p.ExecutablePath)) return false; // the Claude Code CLI is claude.exe too
                var dir = RunningMap.UserDataDir(p.CommandLine);
                return profile.IsDefault ? dir is null : want.Equals(dir, StringComparison.OrdinalIgnoreCase);
            }).ToList();
            if (mine.Count == 0) return [];
            var ids = mine.Select(p => p.Id).ToList();
            return _hasWindow(ids) ? [] : mine.Where(p => !ids.Contains(p.ParentId)).ToList();
        }
        catch (Exception) { return []; }
    }

    /// <summary>Ends the stale processes of one profile: only the PIDs found for its folder, never by name.</summary>
    public async Task<List<StoppedProcess>> StopAsync(ProfileListItem profile, IAppControl app, CancellationToken ct = default)
    {
        var stopped = new List<StoppedProcess>();
        foreach (var p in Find(profile)) stopped.Add(new StoppedProcess(p.Id, await app.StopAsync(p.Id, "claude", ct).ConfigureAwait(false)));
        return stopped;
    }

    /// <summary>True when the profile has processes but none shows a window for the whole wait, one check a second.</summary>
    public async Task<bool> LaunchStuckAsync(ProfileListItem profile, int waitSeconds = 10, CancellationToken ct = default)
    {
        for (var i = 0; i < waitSeconds; i++)
        {
            if (Find(profile).Count == 0) return false;
            await _delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        }
        return true;
    }
}

/// <summary>Whether any of these processes owns a visible top-level window.</summary>
public static class VisibleWindows
{
    private delegate bool EnumProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);

    public static bool Any(IReadOnlyList<int> processIds)
    {
        var want = processIds.Select(id => (uint)id).ToHashSet();
        var found = false;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var pid);
            if (!want.Contains(pid) || !IsWindowVisible(window)) return true;
            found = true;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
