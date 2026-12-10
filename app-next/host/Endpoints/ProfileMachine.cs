using Switcher.Core;

namespace Switcher;

/// <summary>Where this user's switcher lives, and the parts both the profile writes and the sign-in routing are made of.</summary>
public sealed record ProfileMachine(
    SettingsStore Settings, string Home, Func<InstallInfo?> Install, Func<ProfilePaths> Paths, LauncherCommand Command, ProfileIcons Icons)
{
    public static ProfileMachine Current(SettingsStore settings)
    {
        var folders = InstallFolders.Current();
        var home = Path.Combine(folders.LocalAppData, "ClaudeProfiles", ".switcher");
        var detection = new InstallDetection(new WindowsClaudeSystem(), folders);
        InstallInfo? Install() => detection.Resolve(settings, allowCache: true);
        ProfilePaths Paths()
        {
            var install = Install();
            return new(folders.LocalAppData, install?.DefaultProfilePath ?? Path.Combine(folders.AppData, "Claude"), install?.IsMsix ?? false);
        }
        var command = HostCommand(home);
        var icons = new ProfileIcons(Path.Combine(home, "icons"), () => Install()?.Exe ?? "",
            id => TaskbarIdentity.BadgeColor(settings, id, ProfilesList.Local().Get(skipStatus: true).Select(p => p.Id)));
        return new(settings, home, Install, Paths, command, icons);
    }

    /// <summary>
    /// Shortcuts and taskbar buttons run this app through its script (<see cref="AppInstallPath"/>). Where it may not be named,
    /// writing a shortcut is refused and the command is <see cref="RefusedScript"/>.
    /// </summary>
    public static LauncherCommand HostCommand(string home)
    {
        var app = AppInstallPath.Resolve();
        var command = LauncherCommand.For(home, InstalledOldScript(home));
        return app.Script is { } script ? command with { Script = script }
            : command with { Script = RefusedScript(InstalledOldScript(home), AppPaths.AppRoot()), Refusal = app.Refusal };
    }

    private static string InstalledOldScript(string home) => Path.Combine(home, "ClaudeSwitcher.ps1");

    /// <summary>
    /// What a build that may not name itself runs: the installed old script while it is there, else the SessionManager.ps1 of the
    /// main checkout that holds the worktree.
    /// </summary>
    public static string RefusedScript(string oldScript, string appRoot)
    {
        if (File.Exists(oldScript)) return oldScript;
        var worktrees = appRoot.IndexOf(@"\.worktrees\", StringComparison.OrdinalIgnoreCase);
        return Path.Combine(worktrees < 0 ? appRoot : Path.Combine(appRoot[..worktrees], "app-next"), "SessionManager.ps1");
    }

    /// <summary>
    /// What the claude:// handler runs while this app registers it: the app's script, unless the handler is still the old
    /// switcher's and that script is still there, which only the cutover changes.
    /// </summary>
    public static string RouterCommand(IUserRegistry registry, LauncherCommand command, string oldScript)
    {
        var theirs = File.Exists(oldScript) &&
            (registry.GetValue(RouterKeys.Windows.ProgIdCommandKey, "") ?? "").Contains("ClaudeSwitcher.ps1", StringComparison.OrdinalIgnoreCase);
        return RouterRegistration.PowerShellCommand(theirs ? oldScript : command.Script, command.SystemRoot, command.Headless);
    }

    /// <summary>
    /// Update-SignInRouting as a profile launches: while routing is on, one that is not signed in yet is the one whose sign-in
    /// to expect, and the claude:// handler is taken back once Claude has started and rewritten it. The task is that taking
    /// back: a process that is about to end waits for it.
    /// </summary>
    public static Task BeforeLaunch(SignInRouter router, ProfilePaths paths, string id)
    {
        if (!router.IsOn()) return Task.CompletedTask;
        var isDefault = id.Equals(ProfilePaths.DefaultName, StringComparison.OrdinalIgnoreCase);
        router.BeforeLaunch(new RouteProfile(id, id, isDefault, paths.ProfilePath(id), null));
        return router.RetakeAsync();
    }

    /// <summary>The sign-in router of S8 on the real registry.</summary>
    public SignInRouter Router(ProfileLauncher launcher)
    {
        var shell = new WindowsClaudeShell();
        var registry = new UserRegistry();
        var registration = new RouterRegistration(registry, RouterKeys.Windows, Home,
            () => RouterCommand(registry, Command, InstalledOldScript(Home)), ShellQueries.LinkHandlerProgId);
        var host = new LauncherRouteHost(launcher, shell, new IdentityStamper(new WindowsTaskbarWindows(), Icons, Command));
        return new SignInRouter(Settings, Paths(), registration, new PendingSignIn(Home), new RouterLog(Home), host);
    }
}
