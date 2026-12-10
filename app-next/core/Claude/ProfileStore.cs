using System.Text.Json;

namespace Switcher.Core;

public sealed record ClaudeProfile(string Id, string Name, bool IsDefault, string Path, string SessionRoot, string[] UsageDirs);

/// <summary>Where the Claude profiles live: the rules of Get-ProfileList, Get-ProfilePath and Get-CodeSessionRoot. Read only.</summary>
public sealed class ProfileStore(string localAppData, string roamingAppData)
{
    private const string Prefix = "ClaudeProfile-";

    public static ProfileStore Local() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    public List<ClaudeProfile> List()
    {
        var package = Dirs(System.IO.Path.Combine(localAppData, "Packages"), "Claude_*")
            .FirstOrDefault(d => Directory.Exists(System.IO.Path.Combine(d.FullName, "LocalCache", "Roaming", "Claude")));
        var defaultPath = package is null
            ? System.IO.Path.Combine(roamingAppData, "Claude")
            : System.IO.Path.Combine(package.FullName, "LocalCache", "Roaming", "Claude");

        var profileRoot = System.IO.Path.Combine(localAppData, "ClaudeProfiles");
        var labels = Labels(System.IO.Path.Combine(profileRoot, "settings.json"));
        var ids = Dirs(localAppData, Prefix + "*").Select(d => d.Name[Prefix.Length..])
            .Concat(Dirs(profileRoot, "*").Where(d => !d.Name.StartsWith('.') && !d.Attributes.HasFlag(FileAttributes.ReparsePoint)).Select(d => d.Name))
            .Where(id => id.Length > 0 && id != "Default")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);

        return ids.Prepend("Default").Select(id =>
        {
            var isDefault = id == "Default";
            var path = isDefault ? defaultPath : System.IO.Path.Combine(localAppData, Prefix + id);
            var legacy = System.IO.Path.Combine(profileRoot, id);
            if (!isDefault && Directory.Exists(legacy) && !File.Exists(System.IO.Path.Combine(path, "config.json"))) path = legacy;
            var sessions = SessionRoot(path, isDefault, package, defaultPath);
            var usage = new List<string> { System.IO.Path.GetDirectoryName(sessions)!, path };
            if (Redirected(path, package) is { } cached) usage.Add(cached);
            return new ClaudeProfile(id, labels.GetValueOrDefault(id, id), isDefault, path, sessions, [.. usage]);
        }).ToList();
    }

    // Store builds redirect LocalAppData writes into the package's LocalCache
    private string? Redirected(string path, DirectoryInfo? package)
    {
        var prefix = localAppData.TrimEnd('\\') + "\\";
        if (package is null || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        return System.IO.Path.Combine(package.FullName, "LocalCache", "Local", path[prefix.Length..]);
    }

    private string SessionRoot(string path, bool isDefault, DirectoryInfo? package, string defaultPath)
    {
        const string Sessions = "claude-code-sessions";
        if (isDefault && package is not null)
        {
            var modern = System.IO.Path.Combine(localAppData, "Claude-Data", package.Name, Sessions);
            if (Directory.Exists(modern)) return modern;
        }
        if (Redirected(path, package) is { } cached && Directory.Exists(System.IO.Path.Combine(cached, Sessions))) return System.IO.Path.Combine(cached, Sessions);
        return System.IO.Path.Combine(path, Sessions);
    }

    private static IEnumerable<DirectoryInfo> Dirs(string path, string pattern)
    {
        try { return new DirectoryInfo(path).GetDirectories(pattern); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static Dictionary<string, string> Labels(string settings)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settings));
            if (doc.RootElement.TryGetProperty("Labels", out var labels) && labels.ValueKind == JsonValueKind.Object)
                foreach (var p in labels.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString()!;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return map;
    }
}
