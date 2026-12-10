using System.Text.Json.Nodes;

namespace Switcher.Core;

public sealed record ClaudeProfile(string Id, string Name, bool IsDefault, string Path, string SessionRoot, string[] UsageDirs);

/// <summary>
/// The Claude profiles (Get-ProfileList). Where each one's data lives is <see cref="ProfilePaths"/>, its label comes from
/// <see cref="SettingsStore"/>. Read only.
/// </summary>
public sealed class ProfileStore(string localAppData, string roamingAppData)
{
    public static ProfileStore Local() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    public List<ClaudeProfile> List()
    {
        // the Store build is the one whose package holds a Claude data folder
        var package = Dirs(System.IO.Path.Combine(localAppData, "Packages"), "Claude_*")
            .Select(d => System.IO.Path.Combine(d.FullName, "LocalCache", "Roaming", "Claude"))
            .FirstOrDefault(Directory.Exists);
        var paths = new ProfilePaths(localAppData, package ?? System.IO.Path.Combine(roamingAppData, "Claude"), msix: package is not null);
        var labels = new SettingsStore(System.IO.Path.Combine(paths.ProfileRoot, "settings.json")).Get("Labels") as JsonObject;

        var ids = Dirs(localAppData, ProfilePaths.ProfileDirPrefix + "*").Select(d => d.Name[ProfilePaths.ProfileDirPrefix.Length..])
            .Concat(Dirs(paths.ProfileRoot, "*").Where(d => !d.Name.StartsWith('.') && !ProfilePaths.IsJunction(d.FullName)).Select(d => d.Name))
            .Where(id => id.Length > 0 && !id.Equals(ProfilePaths.DefaultName, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);

        return ids.Prepend(ProfilePaths.DefaultName).Select(id =>
        {
            var isDefault = id == ProfilePaths.DefaultName;
            var path = paths.ProfilePath(id);
            var sessions = paths.CodeSessionRoot(path, isDefault);
            var usage = new List<string> { System.IO.Path.GetDirectoryName(sessions)!, path };
            if (paths.Redirected(path) is { } cached) usage.Add(cached);
            return new ClaudeProfile(id, Label(labels, id), isDefault, path, sessions, [.. usage]);
        }).ToList();
    }

    private static string Label(JsonObject? labels, string id)
    {
        var label = labels?.FirstOrDefault(p => p.Key.Equals(id, StringComparison.OrdinalIgnoreCase)).Value;
        return label is JsonValue value && value.TryGetValue<string>(out var text) ? text : id;
    }

    private static IEnumerable<DirectoryInfo> Dirs(string path, string pattern)
    {
        try { return new DirectoryInfo(path).GetDirectories(pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
