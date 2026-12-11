using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>Reason: "" (idle), "running" or "cannot-check".</summary>
public sealed record IdleResult(bool Idle, IReadOnlyList<int> Pids, string Reason);

/// <summary>
/// The one check that a profile's app is not running, made before its data is changed (Test-ProfileIdle). Never throws: when the
/// process list cannot be read the answer is not idle, so the caller does nothing. Always reads the list again.
/// </summary>
public sealed class ProfileGuard(RunningMap running)
{
    public IdleResult TestClaude(string? profilePath, Regex desktopExe, string defaultProfilePath) => Check(() =>
    {
        if (string.IsNullOrEmpty(profilePath)) throw new ArgumentException("the profile has no path", nameof(profilePath));
        return Find(running.Claude(desktopExe, defaultProfilePath, fresh: true), profilePath.TrimEnd('\\'));
    });

    public IdleResult TestCodex(bool isDefault, string? userDataDir) => Check(() =>
        Find(running.Codex(fresh: true), isDefault || string.IsNullOrEmpty(userDataDir) ? "" : userDataDir.TrimEnd('\\')));

    /// <summary>The profile with that --user-data-dir, Default for null.</summary>
    public IdleResult TestAntigravity(string exe, string? userDataDir = null) => Check(() =>
    {
        var map = running.AntigravityProfiles(exe, fresh: true);
        if (map.Unknown && userDataDir is not null) throw new InvalidOperationException("a process of the app could not be read");
        if (userDataDir is null) return map.Default;
        return map.Roots.TryGetValue(RunningMap.CanonicalDir(userDataDir), out var pid) ? pid : null;
    });

    private static int? Find(Dictionary<string, int> map, string key) => map.TryGetValue(key, out var pid) ? pid : null;

    private static IdleResult Check(Func<int?> find)
    {
        try
        {
            return find() is int pid ? new IdleResult(false, [pid], "running") : new IdleResult(true, [], "");
        }
        catch (Exception)
        {
            return new IdleResult(false, [], "cannot-check");
        }
    }
}
