using Switcher.Core;

namespace Switcher;

/// <summary>Whether a profile of any harness is closed, asked of Windows anew on every call (UI-43).</summary>
public static class ProfileChecks
{
    private static readonly IdleResult Unknown = new(false, [], "cannot-check");

    public static IdleResult Check(QueueProfile profile)
    {
        bool Same(string id) => id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase);
        try
        {
            switch (profile.Harness)
            {
                case "claude":
                    var folders = InstallFolders.Current();
                    var settings = new SettingsStore(Path.Combine(folders.LocalAppData, "ClaudeProfiles", "settings.json"));
                    if (new InstallDetection(new WindowsClaudeSystem(), folders).Resolve(settings, allowCache: true) is not { } install) return Unknown;
                    var paths = new ProfilePaths(folders.LocalAppData, install.DefaultProfilePath, install.IsMsix);
                    var list = new ProfilesList(paths, settings, () => new Dictionary<string, int>());
                    if (ChatProfile.From(list, paths).FirstOrDefault(p => Same(p.Id)) is not { } claude) return Unknown;
                    return new ProfileGuard(new RunningMap(new WmiProcessSource()))
                        .TestClaude(claude.Path, RunningMap.DesktopExePattern(install.Exe, install.IsMsix), paths.DefaultProfilePath);
                case "codex":
                    var codex = CodexServices.Windows();
                    return codex.Profiles.Known().FirstOrDefault(p => Same(p.Id)) is { } home
                        ? codex.Guard.TestCodex(home.IsDefault, home.UserDataDir) : Unknown;
                case "agy":
                    var agy = AgyServices.Windows();
                    var guard = new ProfileGuard(new RunningMap(new WmiProcessSource()));
                    return agy.Profiles.Get().FirstOrDefault(p => Same(p.Id)) is { } app
                        ? guard.TestAntigravity(app.Exe, app.UserDataDir) : Unknown;
                default:
                    return Unknown;
            }
        }
        // not knowing blocks, as everywhere
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.WriteLine($"queue: {profile.Name} could not be checked: {ex.Message}");
            return Unknown;
        }
    }
}
