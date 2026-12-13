using System.Diagnostics;
using System.Text;

namespace Switcher.Core;

/// <summary>
/// One account of Antigravity. <c>Kind</c> is "app", "ide" or "cli" (the agy CLI). The default of each shares the computer's
/// sign-in; an isolated one of the app has its own user folder (IsolatedHome) and Electron folder (UserDataDir).
/// </summary>
public sealed record AgyProfile(string Id, string Name, string Exe, string? Version, string DataDir, int? Pid, string Kind,
    bool IsDefault = true, string? IsolatedHome = null, string? UserDataDir = null);

/// <summary>
/// Antigravity and Antigravity IDE (Harness.Antigravity.Profiles.ps1), the agy CLI where its folder is, and the isolated
/// profiles under .agy-profiles of the user folder. Labels are kept in settings.json under Harnesses.antigravity.Labels.
/// Nothing here reads or writes
/// credentials.
/// </summary>
public sealed class AgyProfiles
{
    private const string App = "app", Ide = "ide", Cli = "cli", CliName = "Antigravity CLI";
    // the language server of an install that can keep its sign-in in a file under the user folder names this
    private const string FileTokenFlag = "AGY_CLI_FORCE_FILE_TOKEN_STORAGE";
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    private static readonly (string Id, string Name, string Exe, string Data)[] Apps =
    [
        (App, "Antigravity", @"Antigravity\Antigravity.exe", @".gemini\antigravity"),
        (Ide, "Antigravity IDE", @"Antigravity IDE\Antigravity IDE.exe", @".gemini\antigravity-ide"),
    ];

    private readonly string programsDir, userProfile;
    private readonly SettingsStore? settings;
    private readonly Func<string, int?> main;
    private readonly Func<string, AgyRunning>? running;
    private readonly Func<string, string?> version;
    private readonly Func<string?> findCli;

    /// <summary>
    /// The two apps and the agy CLI only. <paramref name="running"/> gives the main process of an exe (<see cref="RunningMap.Antigravity"/>);
    /// <paramref name="cli"/> finds agy.exe (<see cref="AgyUsage.FindCli"/>): without it the CLI has no exe and never counts as running.
    /// </summary>
    public AgyProfiles(string programsDir, string userProfile, Func<string, int?> running, Func<string, string?>? version = null,
        Func<string?>? cli = null)
    {
        findCli = cli ?? (() => null);
        (this.programsDir, this.userProfile, main) = (programsDir, userProfile, running);
        this.version = version ?? (exe => File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).ProductVersion : null);
    }

    /// <summary>With the isolated profiles. <paramref name="running"/> is <see cref="RunningMap.AntigravityProfiles"/>.</summary>
    public AgyProfiles(string programsDir, string userProfile, SettingsStore settings, Func<string, AgyRunning> running,
        Func<string, string?>? version = null, Func<string?>? cli = null)
        : this(programsDir, userProfile, exe => running(exe).Default, version, cli)
    {
        (this.settings, this.running) = (settings, running);
    }

    public string Root => Path.Combine(userProfile, ".agy-profiles");

    private string AppExe => Path.Combine(programsDir, Apps[0].Exe);

    /// <summary>Folders named spike* are test profiles: listed only with <paramref name="includeTest"/>, which lookups by name use.</summary>
    public List<AgyProfile> Get(bool includeTest = false)
    {
        var labels = ProfileLabels.Read(settings, "antigravity");
        string Name(string id, string name) => labels.GetValueOrDefault(id) is { Length: > 0 } label ? label : name;

        var list = Apps
            .Select(a => (a, Exe: Path.Combine(programsDir, a.Exe)))
            .Where(x => File.Exists(x.Exe))
            .Select(x => new AgyProfile(x.a.Id, Name(x.a.Id, x.a.Name), x.Exe, version(x.Exe),
                Path.Combine(userProfile, x.a.Data), main(x.Exe), x.a.Id))
            .ToList();
        var cliData = Path.Combine(userProfile, @".gemini\antigravity-cli");
        if (Directory.Exists(cliData))
        {
            var agy = findCli() ?? "";
            list.Add(new AgyProfile(Cli, CliName, agy, version(agy), cliData, agy.Length == 0 ? null : main(agy), Cli));
        }
        if (running is null || !Directory.Exists(Root)) return list;

        var exe = AppExe;
        var map = running(exe);
        foreach (var folder in new DirectoryInfo(Root).GetDirectories().OrderBy(d => d.Name, StringComparer.InvariantCultureIgnoreCase))
        {
            var home = Path.Combine(folder.FullName, "home");
            var electron = Path.Combine(folder.FullName, "electron");
            if (!Directory.Exists(home) || !Directory.Exists(electron) ||
                !includeTest && folder.Name.StartsWith("spike", StringComparison.OrdinalIgnoreCase)) continue;
            int? pid = map.Roots.TryGetValue(RunningMap.CanonicalDir(electron), out var found) ? found : null;
            list.Add(new AgyProfile(folder.Name, Name(folder.Name, folder.Name), exe, version(exe),
                Path.Combine(home, Apps[0].Data), pid, App, false, home, electron));
        }
        return list;
    }

    public AgyProfile? Resolve(string name) => Get(includeTest: true).FirstOrDefault(p => Same.Equals(p.Id, name) || Same.Equals(p.Name, name));

    /// <summary>Why a name cannot be used, or null. <paramref name="exceptId"/> is the profile being renamed.</summary>
    public string? NameProblem(string name, string? exceptId = null)
    {
        // the two apps and the CLI hold their names whether they are installed or not
        if (Apps.Any(a => Same.Equals(a.Id, name)) || Same.Equals(Cli, name)) return $"'{name}' is a reserved name.";
        return ProfileNames.Problem(name, () => Apps.Select(a => (a.Id, a.Name)).Append((Id: Cli, Name: CliName))
            .Concat(Get(includeTest: true).Select(p => (p.Id, p.Name)))
            .Where(p => !Same.Equals(p.Id, exceptId)));
    }

    /// <summary>
    /// Whether this install can keep a sign-in in a file of its own user folder. Only a cheap look at the language server,
    /// not a proof; false when it cannot be read.
    /// </summary>
    public static bool SupportsFileTokenStorage(string exe)
    {
        var server = Path.Combine(Path.GetDirectoryName(exe)!, "resources", "bin", "language_server.exe");
        var needle = Encoding.ASCII.GetBytes(FileTokenFlag);
        try
        {
            using var stream = new FileStream(server, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[1 << 20];
            var kept = 0;
            int read;
            while ((read = stream.Read(buffer, kept, buffer.Length - kept)) > 0)
            {
                if (buffer.AsSpan(0, kept + read).IndexOf(needle) >= 0) return true;
                // the end is looked at again with the next chunk, for a name that lies across both
                var end = Math.Min(kept + read, needle.Length - 1);
                buffer.AsSpan(kept + read - end, end).CopyTo(buffer);
                kept = end;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public AgyProfile Create(string name)
    {
        Required();
        if (NameProblem(name) is { } problem) throw new AgyException(problem);
        if (!SupportsFileTokenStorage(AppExe))
            throw new AgyException("This Antigravity cannot keep a second account apart. Update Antigravity first.");
        var folder = Path.Combine(Root, name);
        AgyPaths.Check(Root, folder);
        if (Directory.Exists(folder) || File.Exists(folder)) throw new AgyException($"A folder already exists at {folder}.");
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "home"));
            Directory.CreateDirectory(Path.Combine(folder, "electron"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // made by this call, and empty
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            throw new AgyException($"The profile could not be created: {ex.Message}");
        }
        return Get(includeTest: true).First(p => Same.Equals(p.Id, name));
    }

    /// <summary>A label only: the folder keeps its name.</summary>
    public void Rename(AgyProfile profile, string newName)
    {
        Required();
        if (profile.Kind is Ide or Cli) throw new AgyException($"{profile.Name} cannot be renamed.");
        if (NameProblem(newName, profile.Id) is { } problem) throw new AgyException(problem);
        ProfileLabels.Set(settings!, "antigravity", profile.Id, newName);
    }

    public void Remove(AgyProfile profile, ProfileGuard guard)
    {
        Required();
        if (profile.IsDefault) throw new AgyException($"{profile.Name} cannot be removed.");
        var idle = guard.TestAntigravity(profile.Exe, profile.UserDataDir);
        if (!idle.Idle)
            throw new AgyException($"profile-running: {profile.Name}" +
                (idle.Reason == "cannot-check" ? " (the running apps could not be checked)" : " is running. Close it first."));
        var folder = new DirectoryInfo(Path.GetFullPath(Path.Combine(Root, profile.Id)));
        if (!Same.Equals(folder.Parent?.FullName, Path.GetFullPath(Root).TrimEnd('\\')))
            throw new AgyException($"Refusing to delete a folder outside {Root}");
        foreach (var path in new[] { folder.FullName, Path.Combine(folder.FullName, "home"), Path.Combine(folder.FullName, "electron") })
            AgyPaths.Check(Root, path);
        AgyPaths.CheckOverlaps(Get(includeTest: true));
        if (folder.Exists && Held(folder))
            throw new AgyException($"Some files of '{profile.Name}' are in use. Close the browser window that opened for its sign-in " +
                "(it keeps running after Antigravity closes), then try again.");
        if (folder.Exists) DeleteTree(folder);
        ProfileLabels.Set(settings!, "antigravity", profile.Id, "");
    }

    // asked before anything is deleted, so that a profile is never half removed; links are not followed
    private static bool Held(DirectoryInfo folder)
    {
        foreach (var entry in folder.GetFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (entry is DirectoryInfo inner)
            {
                if (Held(inner)) return true;
                continue;
            }
            try { using var open = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
        return false;
    }

    // a link is removed and never followed; Directory.Delete(recursive) fails on a junction inside the tree
    private static void DeleteTree(DirectoryInfo folder)
    {
        foreach (var entry in folder.GetFileSystemInfos())
        {
            var link = entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
            if (!link && entry is DirectoryInfo inner) { DeleteTree(inner); continue; }
            // read-only files would stop the delete
            if (!link && entry is FileInfo { IsReadOnly: true } file) file.IsReadOnly = false;
            entry.Delete();
        }
        folder.Delete();
    }

    private void Required()
    {
        if (settings is null) throw new InvalidOperationException("these profiles were made without the isolated ones");
    }
}
