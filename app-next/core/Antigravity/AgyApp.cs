using System.Diagnostics;

namespace Switcher.Core;

/// <summary>Where Antigravity processes are started and their windows shown. Tests replace it, so none starts the app.</summary>
public interface IAgySystem
{
    /// <summary>With <paramref name="shell"/> as the user would start it. A null value in <paramref name="env"/> removes the variable.</summary>
    void Start(string exe, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env, bool shell);

    bool ShowWindow(int pid);
}

public sealed class WindowsAgySystem(Func<int, bool> showWindow) : IAgySystem
{
    public void Start(string exe, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env, bool shell)
    {
        using var process = Process.Start(Info(exe, args, env, shell));
    }

    public bool ShowWindow(int pid) => showWindow(pid);

    // the variables are set for the child only; this process keeps its own
    public static ProcessStartInfo Info(string exe, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env, bool shell)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = shell };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var (name, value) in env)
            if (value is null) info.Environment.Remove(name);
            else info.Environment[name] = value;
        return info;
    }
}

/// <summary>
/// Start, add account and shortcut of Antigravity. The two apps are started as the user would; an isolated profile gets its
/// own user folder and Electron folder. The sign-in token of a profile is only tested for, never read.
/// </summary>
/// <param name="loginLock">One account is added at a time, machine wide. Tests give a name of their own.</param>
public sealed class AgyApp(AgyProfiles profiles, IAgySystem system, ProfileGuard guard, string? loginLock = null)
{
    private const string LoginMutex = @"Local\HarnessSwitcher-AgyLogin";
    private static readonly string[] Inherited = ["ANTIGRAVITY_GEMINI_DIR", "ANTIGRAVITY_APP_DATA_DIR", "JETSKI_OAUTH_TOKEN"];

    /// <summary>Whether an isolated profile was signed in inside the app; null for the two apps, which are not asked.</summary>
    public static bool? SignedIn(AgyProfile profile) => profile.IsolatedHome is not { } home ? null
        : File.Exists(Path.Combine(home, ".gemini", "jetski-standalone-oauth-token"));

    public static Dictionary<string, string?> Environment(AgyProfile profile)
    {
        var variables = new Dictionary<string, string?>
        {
            ["USERPROFILE"] = profile.IsolatedHome, ["HOME"] = profile.IsolatedHome, ["AGY_CLI_FORCE_FILE_TOKEN_STORAGE"] = "1",
        };
        foreach (var name in Inherited) variables[name] = null;
        return variables;
    }

    /// <summary>"focused" when its window could be brought forward, "started" otherwise.</summary>
    public string Start(AgyProfile profile)
    {
        if (profile.Kind == "cli") throw new AgyException("Antigravity CLI runs in a terminal.");
        if (profile.IsDefault)
        {
            if (profile.Pid is { } open && system.ShowWindow(open)) return "focused";
            // through the shell: no arguments and no environment of ours
            system.Start(profile.Exe, [], new Dictionary<string, string?>(), shell: true);
            return "started";
        }
        if (!AgyProfiles.SupportsFileTokenStorage(profile.Exe))
            throw new AgyException("This Antigravity cannot keep a second account apart. Update Antigravity first.");
        AgyPaths.Check(profiles.Root, profile.IsolatedHome!);
        AgyPaths.Check(profiles.Root, profile.UserDataDir!);
        var state = guard.TestAntigravity(profile.Exe, profile.UserDataDir);
        if (state.Reason == "cannot-check") throw new AgyException("The running apps could not be checked, so nothing was started.");
        if (!state.Idle && state.Pids.Any(system.ShowWindow)) return "focused";
        system.Start(profile.Exe, [$"--user-data-dir={profile.UserDataDir}"], Environment(profile), shell: false);
        return "started";
    }

    /// <summary>
    /// A new profile, opened for its sign-in inside the app: "started", or "busy" when another add is running, and then nothing
    /// was created. A profile that could not be started is removed again.
    /// </summary>
    public string AddAccount(string name)
    {
        using var mutex = new Mutex(false, loginLock ?? LoginMutex);
        var held = false;
        try
        {
            try { held = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { held = true; }
            if (!held) return "busy";
            var profile = profiles.Create(name);
            try { Start(profile); }
            catch
            {
                try { profiles.Remove(profile, guard); }
                // what stopped the start is what is told
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                throw;
            }
            return "started";
        }
        finally
        {
            if (held) mutex.ReleaseMutex();
        }
    }

    /// <summary>
    /// "Antigravity - &lt;name&gt;.lnk" in the folder; returns its path. The IDE has none. The installer's own
    /// "Antigravity.lnk" has another name, and a link of that name which is not ours is left as it is.
    /// </summary>
    public string Shortcut(AgyProfile profile, string directory, LauncherCommand launcher)
    {
        if (profile.Kind == "ide") throw new AgyException("Antigravity IDE keeps its own shortcut.");
        if (profile.Kind == "cli") throw new AgyException("Antigravity CLI runs in a terminal.");
        var (target, arguments, show) = profile.IsDefault ? (profile.Exe, "", 1) : launcher.Link($"-Launch \"antigravity:{profile.Id}\"");
        Directory.CreateDirectory(directory);
        var path = ShortcutPath(profile, directory);
        if (File.Exists(path) && !(ShellLinks.Read(path) is var old && (Launches(old, profile) ||
                old.Target.Equals(target, StringComparison.OrdinalIgnoreCase) && old.Arguments == arguments)))
            throw new AgyException($"A shortcut named '{Path.GetFileNameWithoutExtension(path)}' already exists.");
        ShellLinks.Save(path, new(target, arguments, $"{profile.Exe},0", $"Open Antigravity with the '{profile.Name}' account",
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), show));
        return path;
    }

    /// <summary>Deletes the link of the profile's current name, if it is one that starts this profile.</summary>
    public static void RemoveShortcut(AgyProfile profile, string directory)
    {
        var path = ShortcutPath(profile, directory);
        if (File.Exists(path) && Launches(ShellLinks.Read(path), profile)) File.Delete(path);
    }

    private static string ShortcutPath(AgyProfile profile, string directory) => Path.Combine(directory, $"Antigravity - {profile.Name}.lnk");

    private static bool Launches(ShellLinkData link, AgyProfile profile) =>
        link.Arguments.Contains($"-Launch \"antigravity:{profile.Id}\"", StringComparison.OrdinalIgnoreCase);
}
