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

    /// <summary>Shortcuts and taskbar buttons run this app (<see cref="AppInstallPath"/>).</summary>
    public static LauncherCommand HostCommand(string home)
    {
        var app = AppInstallPath.Resolve();
        return LauncherCommand.For(home, Path.GetFullPath(Path.Combine(AppPaths.AppRoot(), "..", "ClaudeSwitcher.ps1")))
            with { Exe = app.Exe ?? Environment.ProcessPath, Refusal = app.Refusal };
    }

    /// <summary>
    /// What the claude:// handler runs while this app registers it: the app, unless the handler is still the script's, which only
    /// the cutover changes; the script where the app may not be named.
    /// </summary>
    public static string RouterCommand(IUserRegistry registry, LauncherCommand command, string? exe) =>
        exe is not null && !(registry.GetValue(RouterKeys.Windows.ProgIdCommandKey, "") ?? "").Contains("ClaudeSwitcher.ps1", StringComparison.OrdinalIgnoreCase)
            ? RouterRegistration.AppCommand(exe)
            : RouterRegistration.PowerShellCommand(command.Script, command.SystemRoot, command.Headless);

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
            RouterCommand(registry, Command, AppInstallPath.Resolve().Exe), ShellQueries.LinkHandlerProgId);
        var host = new LauncherRouteHost(launcher, shell, new IdentityStamper(new WindowsTaskbarWindows(), Icons, Command));
        return new SignInRouter(Settings, Paths(), registration, new PendingSignIn(Home), new RouterLog(Home), host);
    }
}
