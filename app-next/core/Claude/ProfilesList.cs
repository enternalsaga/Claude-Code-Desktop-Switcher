using System.Globalization;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>One row of Get-ProfileList. <paramref name="LastUsed"/> is ISO-8601 UTC; it and <paramref name="Pid"/> are null without status.</summary>
public sealed record ProfileListItem(string Id, string Name, string Path, bool IsDefault, int? Pid, string? LastUsed);

/// <summary>
/// The Claude profiles on this computer (Get-ProfileList, Get-ProfileLabels, Get-LastUsed). Read only.
/// <paramref name="running"/> maps a profile folder to the PID of its window (<see cref="RunningMap.Claude"/>); it asks Windows
/// for processes, so a call with status belongs in the background.
/// </summary>
public sealed class ProfilesList(ProfilePaths paths, SettingsStore settings, Func<IReadOnlyDictionary<string, int>> running)
{
    // files Electron and Claude rewrite while running: the folder's own time only moves with its direct children
    private static readonly string[] UsedFiles = ["Preferences", "Local State", "config.json", "window-state.json", @"Network\Cookies"];

    /// <summary>The list of this user's profiles. The install is looked up but nothing is saved.</summary>
    public static ProfilesList Local()
    {
        var folders = InstallFolders.Current();
        var settings = new SettingsStore(System.IO.Path.Combine(folders.LocalAppData, "ClaudeProfiles", "settings.json"));
        var install = new InstallDetection(new WindowsClaudeSystem(), folders).Resolve(settings, allowCache: true);
        var paths = new ProfilePaths(folders.LocalAppData, install?.DefaultProfilePath ?? System.IO.Path.Combine(folders.AppData, "Claude"), install?.IsMsix ?? false);
        var processes = new RunningMap(new WmiProcessSource());
        return new ProfilesList(paths, settings, () => install is null
            ? new Dictionary<string, int>()
            : processes.Claude(RunningMap.DesktopExePattern(install.Exe, install.IsMsix), paths.DefaultProfilePath));
    }

    /// <summary>Where the profile's Code chats are.</summary>
    public string SessionRoot(ProfileListItem profile) => paths.CodeSessionRoot(profile.Path, profile.IsDefault);

    /// <summary>The folders that may hold the profile's usage history, best first.</summary>
    public IReadOnlyList<string> UsageDirs(ProfileListItem profile) => QuotaService.ClaudeUsageDirs(
        SessionRoot(profile), profile.Path, paths.LocalAppData, paths.IsMsix ? paths.DefaultProfilePath : null);

    public List<ProfileListItem> Get(bool skipStatus = false)
    {
        var pids = skipStatus ? null : running();
        var labels = Labels();
        return Ids().Select(id =>
        {
            var path = paths.ProfilePath(id);
            var label = labels.GetValueOrDefault(id);
            int? pid = pids is not null && pids.TryGetValue(path.TrimEnd('\\'), out var found) ? found : null;
            return new ProfileListItem(id, string.IsNullOrEmpty(label) ? id : label, path,
                id.Equals(ProfilePaths.DefaultName, StringComparison.OrdinalIgnoreCase), pid, skipStatus ? null : LastUsed(path));
        }).ToList();
    }

    /// <summary>Default first, then every profile folder: directly under LocalAppData, and those not yet moved from the old place.</summary>
    private IEnumerable<string> Ids()
    {
        var found = Folders(paths.LocalAppData, ProfilePaths.ProfileDirPrefix + "*").Select(d => d.Name[ProfilePaths.ProfileDirPrefix.Length..])
            .Concat(Folders(paths.ProfileRoot, "*").Where(d => !d.Name.StartsWith('.') && !ProfilePaths.IsJunction(d.FullName)).Select(d => d.Name));
        var ids = found.Where(id => id.Length > 0 && !id.Equals(ProfilePaths.DefaultName, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.InvariantCultureIgnoreCase)
            .Order(StringComparer.InvariantCultureIgnoreCase);
        return ids.Prepend(ProfilePaths.DefaultName);
    }

    private static IEnumerable<DirectoryInfo> Folders(string path, string pattern)
    {
        try { return new DirectoryInfo(path).GetDirectories(pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Display names by profile id. A folder name is a profile's permanent id; renaming only changes this label.</summary>
    public Dictionary<string, string> Labels()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (settings.Get("Labels") is JsonObject labels)
            foreach (var (id, label) in labels)
                map[id] = label?.ToString() ?? "";
        return map;
    }

    /// <summary>The newest of the files Claude rewrites; null when Claude never ran against this folder.</summary>
    public static string? LastUsed(string profilePath)
    {
        var newest = UsedFiles.Select(f => System.IO.Path.Combine(profilePath, f)).Where(File.Exists)
            .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max();
        return newest == default ? null : newest.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    }
}
