namespace Switcher.Core;

/// <summary>Gives a profile's windows its taskbar identity and badged icon (Update-ProfileWindowIdentity).</summary>
public sealed class IdentityStamper(ITaskbarWindows windows, IProfileIcons icons, LauncherCommand launcher)
{
    /// <summary>
    /// Tags every window of the process that lacks the profile's identity or icon. True when a visible window carries it now.
    /// Default is never touched: it keeps Claude's identity, so a pinned Claude icon still matches it.
    /// </summary>
    public bool Update(ProfileListItem profile, int pid)
    {
        if (profile.IsDefault) return true;
        var want = TaskbarIdentity.Aumid(profile.Id, profile.Name);
        var icon = icons.Handle(profile);
        var shown = false;
        foreach (var window in windows.ForProcess(pid, includeHidden: true))
        {
            try
            {
                if (windows.GetIdentity(window) != want)
                {
                    windows.SetIdentity(window, want, launcher.Relaunch(profile.Id), $"Claude - {profile.Name}", icons.PathFor(profile) + ",0");
                    windows.SetIcon(window, icon);
                    if (windows.IsVisible(window)) windows.RebuildButton(window);
                }
                // tagged by a process that has exited since, and its icon handle with it
                else if (windows.GetIcon(window) != icon) windows.SetIcon(window, icon);
                shown |= windows.IsVisible(window);
            }
            catch (Exception) { } // a window that closed meanwhile
        }
        return shown;
    }

    public void Rebuild(int pid)
    {
        foreach (var window in windows.ForProcess(pid, includeHidden: false))
        {
            try { windows.RebuildButton(window); }
            catch (Exception) { }
        }
    }
}

/// <summary>
/// Watches one launch for the window Claude is about to show (New-IdentityWatch, Step-IdentityWatch). The caller polls
/// <see cref="Step"/> every 150 ms, so the window is usually tagged before its button exists.
/// </summary>
/// <param name="pid">The process started, or 0 when it is not known.</param>
/// <param name="rebuild">This launch created the Start menu shortcut.</param>
/// <param name="runningPid">The profile's PID from the running map, or 0.</param>
/// <param name="alive">Whether that process is still there.</param>
public sealed class IdentityWatch(
    IdentityStamper stamper, ProfileListItem profile, int pid, bool rebuild, Func<int> runningPid, Func<int, bool> alive, DateTime start)
{
    private readonly DateTime _until = start.AddSeconds(25);
    private DateTime _nextLookup = DateTime.MinValue;
    private DateTime? _rebuildAt;
    private int _pid = pid;

    /// <summary>True when the watch is over: the window is tagged and showing, or time ran out.</summary>
    public bool Step(DateTime now)
    {
        if (now > _until) return true;
        if (_pid != 0 && !alive(_pid)) _pid = 0;
        if (_pid == 0)
        {
            // handed to a running copy, or started through a stub: found by its folder, at most once a second (asks WMI)
            if (now < _nextLookup) return false;
            _nextLookup = now.AddSeconds(1);
            _pid = runningPid();
            if (_pid == 0) return false;
        }
        var shown = stamper.Update(profile, _pid);
        if (!shown || !rebuild) return shown;
        // Windows indexes a new Start menu shortcut a few seconds late; a button made before that shows the plain icon
        if (_rebuildAt is null)
        {
            _rebuildAt = now.AddSeconds(5);
            return false;
        }
        if (now < _rebuildAt) return false;
        stamper.Rebuild(_pid);
        return true;
    }
}
