using System.Diagnostics;

namespace Switcher.Core;

/// <summary>The app-update handling's door (S7) on the launcher and the graceful quit.</summary>
/// <param name="started">Told of each profile started, so the host can watch its window for the taskbar identity.</param>
public sealed class LauncherAppControl(ProfileLauncher launcher, GracefulQuit quit, Action<ProfileListItem, LaunchResult>? started = null)
    : IAppControl
{
    public Task<string> StopAsync(int pid, string expectedName, CancellationToken ct = default) =>
        quit.StopGracefullyAsync(pid, expectedName, ct: ct);

    /// <summary>Throws when no profile has this folder or it did not start.</summary>
    public async Task LaunchAsync(string profilePath, CancellationToken ct = default)
    {
        var key = profilePath.TrimEnd('\\');
        var profile = launcher.Profiles().FirstOrDefault(p => p.Path.TrimEnd('\\').Equals(key, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"No profile has the folder '{profilePath}'.");
        var result = await launcher.LaunchAsync(profile.Id, ct).ConfigureAwait(false);
        if (result.Status == "failed") throw new InvalidOperationException(result.Reason);
        started?.Invoke(profile, result);
    }
}

/// <summary>The profile writes' door (S10): rename and delete carry the profile's shortcuts with them.</summary>
/// <param name="directories">Where Remove looks; the host gives <see cref="ProfileShortcuts.UserDirectories"/>.</param>
public sealed class LauncherProfileShortcuts(ProfileShortcuts shortcuts, IReadOnlyList<string> directories) : IProfileShortcuts
{
    public IReadOnlyList<string> Remove(string label) => ProfileShortcuts.Remove(label, directories);

    public void Create(ProfileListItem profile, string directory) => shortcuts.Profile(profile, directory);

    public bool CanCreate => shortcuts.CanWrite;
}

/// <summary>
/// The sign-in router's door (S8): opens the link through the launcher, then gives the new window the profile's taskbar
/// identity (Start-ClaudeWithLink, Wait-LaunchedIdentity). The router runs and exits, so the watch is waited for here.
/// </summary>
public sealed class LauncherRouteHost(
    ProfileLauncher launcher, IClaudeShell shell, IdentityStamper stamper,
    Func<int, bool>? alive = null, Func<DateTime>? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null) : IRouteHost
{
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);

    public IReadOnlyList<RouteProfile> Profiles() =>
        launcher.Profiles().Select(p => new RouteProfile(p.Id, p.Name, p.IsDefault, p.Path, p.Pid)).ToList();

    public int FrontmostPid(IReadOnlyList<int> processIds) => shell.FrontmostPid(processIds);

    /// <summary>Throws when Claude did not start, so the router can pass the link to Default.</summary>
    public async Task OpenAsync(string link, RouteProfile? target, CancellationToken ct = default)
    {
        var result = await launcher.OpenLinkAsync(link, target?.Id, ct).ConfigureAwait(false);
        if (result.Status == "failed") throw new InvalidOperationException(result.Reason);
        if (target is null || target.IsDefault || result.Pid is not { } pid) return;
        try
        {
            var profile = new ProfileListItem(target.Id, target.Name, target.Path, false, null, null);
            var watch = new IdentityWatch(stamper, profile, pid, rebuild: false,
                () => Profiles().FirstOrDefault(p => p.Id == target.Id)?.Pid ?? 0, alive ?? IsAlive, _now());
            while (!watch.Step(_now())) await (delay ?? Task.Delay)(TimeSpan.FromMilliseconds(150), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { } // cosmetic: the link is already there
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; } // no right to ask: it is there
    }
}
