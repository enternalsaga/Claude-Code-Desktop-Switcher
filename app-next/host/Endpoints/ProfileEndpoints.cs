using System.Diagnostics;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher;

[Bridge("profile.launch", Write = true)] public sealed record ProfileLaunchRequest(string ProfileId) : IRequest<ProfileRunResult>;
[Bridge("profile.quit", Write = true)] public sealed record ProfileQuitRequest(string ProfileId) : IRequest<ProfileRunResult>;
[Bridge("profile.restart", Write = true)] public sealed record ProfileRestartRequest(string ProfileId) : IRequest<ProfileRunResult>;
[Bridge("profile.stopStuck", Write = true)] public sealed record ProfileStopStuckRequest(string ProfileId) : IRequest<ProfileStopResult>;
[Bridge("profile.openFolder")] public sealed record ProfileOpenFolderRequest(string ProfileId) : IRequest<ProfileRunResult>;
[Bridge("profile.stuck")] public sealed record ProfileStuckRequest(string ProfileId) : IJobRequest<ProfileStuckResult>;
[Bridge("profiles.updates")] public sealed record ProfilesUpdatesRequest : IRequest<ProfilesUpdates>;

/// <summary>Status is started, focused, restarted, quit, opened, not-running or failed (with the reason).</summary>
public sealed record ProfileRunResult(string Status, string? Reason = null);
public sealed record ProfileStopResult(int Stopped, int Failed);
public sealed record ProfileStuckResult(bool Stuck);
/// <summary>Claude's versions when it changed since the last start, and the names of the profiles opened again now.</summary>
public sealed record ProfilesUpdates(string? From, string? To, IReadOnlyList<string> Reopened);

/// <summary>What the run actions work with. Tests give doubles, so no test starts or quits a real app.</summary>
public sealed record ProfileRunServices(
    ProfileLauncher Launcher, GracefulQuit Quit, IProcessSource Processes, Func<InstallInfo?> Install, SettingsStore Settings,
    UpdateReopen Reopen, Action<ProfileListItem, LaunchResult> Started, Func<IReadOnlyList<ProfileListItem>> List, Action<string> OpenFolder)
{
    public Func<IReadOnlyList<int>, bool>? HasWindow { get; init; }
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }
    /// <summary>What <see cref="Started"/> does, to be waited for by a process that ends afterwards.</summary>
    public Func<ProfileListItem, LaunchResult, Task>? Finish { get; init; }
    public TimeSpan QuitWait { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The real app: this user's profiles, Windows' processes and Claude.</summary>
    /// <summary>The one launcher of this app, for every endpoint that starts or closes a profile.</summary>
    public static Lazy<ProfileRunServices> Shared { get; } = new(Windows);

    public static ProfileRunServices Windows()
    {
        var folders = InstallFolders.Current();
        var root = Path.Combine(folders.LocalAppData, "ClaudeProfiles");
        var home = Path.Combine(root, ".switcher");
        var settings = new SettingsStore(Path.Combine(root, "settings.json"));
        var detection = new InstallDetection(new WindowsClaudeSystem(), folders);
        InstallInfo? Install() => detection.Resolve(settings, allowCache: true);
        var processes = new WmiProcessSource();
        var quit = new GracefulQuit(processes);
        var command = ProfileMachine.HostCommand(home);
        var icons = new ProfileIcons(Path.Combine(home, "icons"), () => Install()?.Exe ?? "",
            id => TaskbarIdentity.BadgeColor(settings, id, ProfilesList.Local().Get(skipStatus: true).Select(p => p.Id)));
        var startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs");
        var machine = ProfileMachine.Current(settings);
        ProfileLauncher? launcher = null;
        var retaking = Task.CompletedTask;
        var hooks = new LaunchHooks(SignInRouting: id => retaking = ProfileMachine.BeforeLaunch(machine.Router(launcher!), machine.Paths(), id),
            StartMenuShortcut: (profile, install) => new ProfileShortcuts(icons, command, install, home).Ensure(profile, startMenu));
        launcher = new ProfileLauncher(detection, settings, folders.LocalAppData, new WindowsClaudeShell(), processes, quit,
            Path.Combine(root, "switcher-error.log"), hooks);
        var stamper = new IdentityStamper(new WindowsTaskbarWindows(), icons, command);
        var defaultPath = Install()?.DefaultProfilePath ?? Path.Combine(folders.AppData, "Claude");
        return new ProfileRunServices(launcher, quit, processes, Install, settings, new UpdateReopen(home, defaultPath),
            (profile, result) => _ = Stamp(stamper, launcher, profile, result), () => ProfilesList.Local().Get(skipStatus: true),
            path => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false })?.Dispose())
        {
            Finish = async (profile, result) =>
            {
                await Stamp(stamper, launcher, profile, result);
                await retaking;
            },
        };
    }

    // tags the new window with the profile's taskbar identity (Add-IdentityWatch); cosmetic, so a failure is dropped
    private static async Task Stamp(IdentityStamper stamper, ProfileLauncher launcher, ProfileListItem profile, LaunchResult result)
    {
        if (profile.IsDefault) return;
        try
        {
            var watch = new IdentityWatch(stamper, profile, result.Pid ?? 0, result.ShortcutCreated,
                () => launcher.Profiles().FirstOrDefault(p => p.Id == profile.Id)?.Pid ?? 0, IsAlive, DateTime.UtcNow);
            while (!await Task.Run(() => watch.Step(DateTime.UtcNow)).ConfigureAwait(false)) await Task.Delay(150).ConfigureAwait(false);
        }
        catch (Exception ex) { Console.WriteLine($"host: taskbar identity of {profile.Id}: {ex.Message}"); }
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }
}

/// <summary>
/// Launch, quit, restart, open folder, the stuck-start check and the reopening after a Claude update. The Write methods are
/// refused while the old switcher runs; profiles.updates is polled, so it checks that itself and does nothing.
/// </summary>
public static class ProfileEndpoints
{
    private static readonly Lazy<ProfileRunServices> Real = ProfileRunServices.Shared;

    public static void Register(Dispatcher calls, Func<ProfileRunServices>? services = null)
    {
        var get = services ?? (() => Real.Value);
        var updating = new SemaphoreSlim(1, 1);
        var versionSeen = false;

        calls.Handle<ProfileLaunchRequest, ProfileRunResult>(r => Task.Run(() => Launch(get(), r.ProfileId)));
        calls.Handle<ProfileQuitRequest, ProfileRunResult>(r => Task.Run(() => Quit(get(), r.ProfileId)));
        calls.Handle<ProfileRestartRequest, ProfileRunResult>(r => Task.Run(() => Restart(get(), r.ProfileId)));
        calls.Handle<ProfileStopStuckRequest, ProfileStopResult>(r => Task.Run(() => StopStuck(get(), r.ProfileId)));
        calls.Handle<ProfileOpenFolderRequest, ProfileRunResult>(r => Task.Run(() => OpenFolder(get(), r.ProfileId)));
        calls.HandleJob<ProfileStuckRequest, ProfileStuckResult>(async (r, _, cancel) =>
        {
            var s = get();
            return new ProfileStuckResult(await Stale(s).LaunchStuckAsync(Running(s, r.ProfileId), ct: cancel));
        });
        calls.Handle<ProfilesUpdatesRequest, ProfilesUpdates>(_ => Task.Run(async () =>
        {
            if (calls.WritesBlocked || !await updating.WaitAsync(0)) return new ProfilesUpdates(null, null, []);
            try
            {
                var s = get();
                var (from, to) = versionSeen ? (null, null) : ClaudeChanged(s);
                versionSeen = true;
                return new ProfilesUpdates(from, to, await Reopen(s));
            }
            finally { updating.Release(); }
        }));
    }

    // read only, without asking Windows for processes
    private static ProfileListItem Find(ProfileRunServices s, string id) =>
        s.List().FirstOrDefault(p => p.Id == id) ?? throw new BridgeException(BridgeError.Invalid, $"no profile '{id}'");

    private static ProfileListItem Running(ProfileRunServices s, string id) =>
        s.Launcher.Profiles().FirstOrDefault(p => p.Id == id) ?? throw new BridgeException(BridgeError.Invalid, $"no profile '{id}'");

    private static StaleProcesses Stale(ProfileRunServices s)
    {
        var install = s.Install();
        var exe = install is null ? null : RunningMap.DesktopExePattern(install.Exe, install.IsMsix);
        return new StaleProcesses(s.Processes, exe, s.HasWindow, s.Delay);
    }

    private static async Task<ProfileRunResult> Launch(ProfileRunServices s, string id)
    {
        var profile = Find(s, id);
        var result = await s.Launcher.LaunchAsync(profile.Id);
        if (result.Status == "started") s.Started(profile, result);
        return new(result.Status, result.Reason);
    }

    private static async Task<ProfileRunResult> Quit(ProfileRunServices s, string id)
    {
        var profile = Running(s, id);
        if (profile.Pid is not { } pid) return new("not-running");
        await s.Quit.StopGracefullyAsync(pid, "claude");
        var wait = Stopwatch.StartNew();
        while (Running(s, id).Pid is not null)
        {
            if (wait.Elapsed >= s.QuitWait) return new("failed", $"'{profile.Name}' did not quit. Quit it from its tray icon.");
            await Task.Delay(300);
        }
        return new("quit");
    }

    private static async Task<ProfileRunResult> Restart(ProfileRunServices s, string id)
    {
        var profile = Running(s, id);
        if (profile.Pid is not { } pid) return new("not-running");
        var result = await s.Launcher.RestartAsync(profile.Id, pid);
        if (result.Launch is { Status: "started" } launch) s.Started(profile, launch);
        return new(result.Status, result.Reason);
    }

    // only the PIDs found for this profile's folder, and only while none of them shows a window
    private static async Task<ProfileStopResult> StopStuck(ProfileRunServices s, string id)
    {
        var stopped = await Stale(s).StopAsync(Running(s, id), new LauncherAppControl(s.Launcher, s.Quit));
        var failed = stopped.Count(p => p.Mode == "failed");
        return new(stopped.Count - failed, failed);
    }

    private static ProfileRunResult OpenFolder(ProfileRunServices s, string id)
    {
        var profile = Find(s, id);
        if (!Directory.Exists(profile.Path)) return new("failed", $"'{profile.Name}' has no folder yet. Launch it once first.");
        s.OpenFolder(profile.Path);
        return new("opened");
    }

    // The Claude part of Update-AppVersionSnapshot. The other apps' entries of the shared setting stay as the old app left them.
    private static (string? From, string? To) ClaudeChanged(ProfileRunServices s)
    {
        if (s.Install() is not { } install) return (null, null);
        var all = s.Settings.Get(AppVersions.SettingName) as JsonObject;
        var from = (all?["claude"] as JsonObject)?["Version"]?.ToString();
        if (from == install.Version) return (null, null);
        var changed = !string.IsNullOrEmpty(from);
        if (changed)
            s.Reopen.Save(s.Launcher.Profiles().Where(p => p.Pid is not null).Select(p => p.Path), from!, DateTime.UtcNow);
        var next = (JsonObject?)all?.DeepClone() ?? [];
        next["claude"] = new JsonObject { ["Kind"] = install.Kind, ["Version"] = install.Version, ["Exe"] = install.Exe };
        s.Settings.Set(AppVersions.SettingName, next);
        return changed ? (from, install.Version) : (null, null);
    }

    private static async Task<IReadOnlyList<string>> Reopen(ProfileRunServices s)
    {
        List<ProfileListItem>? all = null;
        List<ProfileListItem> Profiles() => all ??= s.Launcher.Profiles();
        // an idle tick reads files only: Windows is asked for processes just when there is something to open
        var folders = s.List().Where(p => !p.IsDefault).Select(p => p.Path).ToList();
        var started = await s.Reopen.TickAsync(DateTime.UtcNow, folders, () => s.Install()?.Version,
            () => Profiles().Where(p => p.Pid is not null).Select(p => p.Path), new LauncherAppControl(s.Launcher, s.Quit, s.Started));
        return started.Select(path => Profiles().FirstOrDefault(p => p.Path.TrimEnd('\\').Equals(path, StringComparison.OrdinalIgnoreCase))?.Name ?? path).ToList();
    }
}
