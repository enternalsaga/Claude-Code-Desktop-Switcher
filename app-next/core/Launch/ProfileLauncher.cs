using System.Diagnostics;
using System.Globalization;

namespace Switcher.Core;

/// <summary><paramref name="Status"/> is "started", "focused" (it was already open) or "failed" with the reason.</summary>
public sealed record LaunchResult(string Status, string? Reason = null, int? Pid = null, bool ShortcutCreated = false);

/// <summary><paramref name="Status"/> is "restarted" or "failed". <paramref name="QuitMode"/> is how the old one quit.</summary>
public sealed record RestartResult(string Status, string? Reason, string QuitMode, LaunchResult? Launch = null);

/// <summary>Opens a profile's Claude. S9 takes this to reopen the profiles it closed; its tests use a double.</summary>
public interface IProfileLauncher
{
    Task<LaunchResult> LaunchAsync(string profileId, CancellationToken ct = default);
}

/// <summary>What the launcher does around a start, each optional: sign-in routing (S8) and the Start menu shortcut.</summary>
/// <param name="StartMenuShortcut">Makes the shortcut when missing; true when it made one.</param>
public sealed record LaunchHooks(Action<string>? SignInRouting = null, Func<ProfileListItem, InstallInfo, bool>? StartMenuShortcut = null);

/// <summary>
/// Start-ClaudeProfile, Start-ClaudeProcess and Restart-ClaudeProfile. The install is looked up on the first launch and again
/// when its executable is gone (an update removes the versioned folder).
/// </summary>
public sealed class ProfileLauncher(
    InstallDetection detection, SettingsStore settings, string localAppData, IClaudeShell shell, IProcessSource processes,
    GracefulQuit quit, string logPath, LaunchHooks? hooks = null, TimeSpan? quitWait = null, string? claudePath = null) : IProfileLauncher
{
    private const string NotFound = "Could not find the Claude desktop app on this computer.\r\n\r\nIf it is installed somewhere unusual, point at it once and the choice is remembered:\r\n    .\\ClaudeSwitcher.ps1 -ClaudePath \"C:\\path\\to\\Claude.exe\"";

    private readonly RunningMap _running = new(processes);
    private InstallInfo? _install;

    public Task<LaunchResult> LaunchAsync(string profileId, CancellationToken ct = default) => Task.Run(() => Launch(profileId), ct);

    /// <summary>Quits the profile's Claude, waits until it has no window, and starts it again.</summary>
    public async Task<RestartResult> RestartAsync(string profileId, int pid, CancellationToken ct = default)
    {
        var mode = await quit.StopGracefullyAsync(pid, "claude", ct: ct).ConfigureAwait(false);
        var wait = Stopwatch.StartNew();
        var limit = quitWait ?? TimeSpan.FromSeconds(15);
        var open = await Task.Run(() => OpenPid(profileId), ct).ConfigureAwait(false);
        while (open is not null && wait.Elapsed < limit)
        {
            await Task.Delay(300, ct).ConfigureAwait(false);
            open = await Task.Run(() => OpenPid(profileId), ct).ConfigureAwait(false);
        }
        if (open is not null)
        {
            var name = Find(profileId)?.Name ?? profileId;
            return new("failed", $"'{name}' did not quit. Quit it from its tray icon, then open it again.", mode);
        }
        var launch = await LaunchAsync(profileId, ct).ConfigureAwait(false);
        return new(launch.Status == "failed" ? "failed" : "restarted", launch.Reason, mode, launch);
    }

    /// <summary>
    /// Starts Claude with a claude:// link in that profile, or in Default for null (Start-ClaudeWithLink). An open profile takes
    /// the link in its own window. The link goes into a command line, so one that is not safe is refused.
    /// </summary>
    public Task<LaunchResult> OpenLinkAsync(string link, string? profileId, CancellationToken ct = default) => Task.Run(() =>
    {
        if (!Links.IsSafe(link)) return new LaunchResult("failed", "That is not a safe claude:// link.");
        try
        {
            if (Install(refresh: _install is not null && !File.Exists(_install.Exe)) is not { } install) return new("failed", NotFound);
            var id = profileId ?? ProfilePaths.DefaultName;
            var path = id.Equals(ProfilePaths.DefaultName, StringComparison.OrdinalIgnoreCase) ? null : Paths(install).ProfilePath(id);
            return new("started", Pid: StartProcess(install, id, LaunchArgs.Line(settings, id, path, link)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new("failed", ex.Message); }
    }, ct);

    /// <summary>The profiles, each with the PID of its window when it is open. Asks Windows for processes.</summary>
    public List<ProfileListItem> Profiles() => Install(refresh: false) is not { } install ? []
        : new ProfilesList(Paths(install), settings, () => _running.Claude(
            RunningMap.DesktopExePattern(install.Exe, install.IsMsix), install.DefaultProfilePath)).Get();

    private LaunchResult Launch(string id)
    {
        try
        {
            if (Install(refresh: _install is not null && !File.Exists(_install.Exe)) is not { } install) return new("failed", NotFound);
            var paths = Paths(install);
            var isDefault = id.Equals(ProfilePaths.DefaultName, StringComparison.OrdinalIgnoreCase);
            var path = paths.ProfilePath(id);
            var open = OpenPid(install, paths, path);
            // a window hidden to the tray has none to show: launching again hands over to the running copy
            if (open is { } running && shell.ShowWindow(running)) return new("focused", Pid: running);
            var status = open is null ? "started" : "focused";

            if (isDefault)
            {
                if (install.IsMsix)
                {
                    shell.OpenAppsFolder(install.AppUserModelId!);
                    return new(status);
                }
                return new(status, Pid: shell.Start(install.Exe, LaunchArgs.Line(settings, id), LaunchArgs.Environment(settings, id)));
            }

            Directory.CreateDirectory(path);
            try { hooks?.SignInRouting?.Invoke(id); }
            catch (Exception ex) { Log($"Could not prepare sign-in routing: {ex.Message}"); }
            // made before Claude starts, so the taskbar finds it when the button is created; cosmetic
            var shortcut = false;
            try
            {
                if (hooks?.StartMenuShortcut is { } make && Find(id) is { } target) shortcut = make(target, install);
            }
            catch (Exception) { }
            return new(status, Pid: StartProcess(install, id, LaunchArgs.Line(settings, id, path)), ShortcutCreated: shortcut);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new("failed", ex.Message);
        }
    }

    // Windows can refuse to run the Store build's Claude.exe from its protected folder: packaged activation takes the same
    // command line, but cannot carry the account's variables
    private int StartProcess(InstallInfo install, string id, string argLine)
    {
        var vars = LaunchArgs.Environment(settings, id);
        Exception direct;
        try { return shell.Start(install.Exe, argLine, vars); }
        catch (Exception ex) when (install.IsMsix && !string.IsNullOrEmpty(install.AppUserModelId)) { direct = ex; }

        int pid;
        try { pid = shell.Activate(install.AppUserModelId!, argLine); }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Could not start Claude for '{id}'.\r\n\r\nStarting Claude.exe directly failed: {direct.Message}\r\nStarting it as a Store app failed too: {ex.Message}");
        }
        var note = $"Started '{id}' through Windows' app activation, because starting Claude.exe directly failed: {direct.Message}";
        if (vars.Count > 0) note += " Its environment variables could not be passed this way.";
        Log(note);
        return pid;
    }

    private InstallInfo? Install(bool refresh)
    {
        if (_install is null || refresh) _install = detection.ResolveAndRemember(settings, allowCache: !refresh, claudePath);
        return _install;
    }

    private ProfilePaths Paths(InstallInfo install) => new(localAppData, install.DefaultProfilePath, install.IsMsix);

    private ProfileListItem? Find(string id) => Install(refresh: false) is not { } install ? null
        : new ProfilesList(Paths(install), settings, () => new Dictionary<string, int>()).Get(skipStatus: true)
            .FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private int? OpenPid(string id) => Install(refresh: false) is { } install
        ? OpenPid(install, Paths(install), Paths(install).ProfilePath(id)) : null;

    private int? OpenPid(InstallInfo install, ProfilePaths paths, string path) =>
        _running.Claude(RunningMap.DesktopExePattern(install.Exe, install.IsMsix), paths.DefaultProfilePath, fresh: true)
            .TryGetValue(path.TrimEnd('\\'), out var pid) ? pid : null;

    private void Log(string message)
    {
        var time = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        try { File.AppendAllText(logPath, $"[{time}] {message}\r\n"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
