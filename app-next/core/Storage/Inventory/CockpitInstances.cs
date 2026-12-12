using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>A Cockpit instance of Claude or Codex: its own data folder. Name is unique among them.</summary>
public sealed record CockpitInstance(string Harness, string Id, string Name, string Dir);

/// <summary>
/// The instances Cockpit Tools runs beside the usual profiles. Its two registries are read for instances[].userDataDir and
/// nothing else: nothing more of them is kept, logged or shown, and no other file of that folder (it holds credential stores)
/// is opened. Ported from DiskAtlas cockpit_instance_dirs.
/// </summary>
public static partial class CockpitInstances
{
    private const string IdPrefix = "cockpit:";

    [GeneratedRegex("-[0-9a-f]{8}$", RegexOptions.IgnoreCase)]
    private static partial Regex HashSuffix();

    public static bool IsCockpit(string profileId) => profileId.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase);

    /// <param name="home">The user's folder.</param>
    public static List<CockpitInstance> Read(string home, Action<string> log, Func<string, bool>? isFixedDrive = null)
    {
        var found = new List<CockpitInstance>();
        var folder = Path.Combine(home, ".antigravity_cockpit");
        if (!RealFolder(folder)) return found;
        foreach (var harness in new[] { "claude", "codex" })
        {
            var usual = Path.Combine(home, "." + harness);
            foreach (var dir in DataDirs(Path.Combine(folder, harness + "_instances.json"), log))
            {
                if (LocalNoLinkFolder(dir, isFixedDrive ?? FixedDrive) is not { } full) continue;
                if (full.Equals(usual, StringComparison.OrdinalIgnoreCase) ||
                    found.Any(i => i.Harness == harness && i.Dir.Equals(full, StringComparison.OrdinalIgnoreCase))) continue;
                var label = "Cockpit · " + HashSuffix().Replace(Path.GetFileName(full), "");
                var name = label;
                for (var n = 2; found.Any(i => i.Harness == harness && i.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++)
                    name = $"{label} ({n})";
                found.Add(new(harness, IdPrefix + StorageInventory.ProfileTag(full), name, full));
            }
        }
        return found;
    }

    /// <summary>The instances whose folder a running process names on its command line.</summary>
    public static List<string> Running(IEnumerable<(string Id, string Dir)> instances, IProcessSource processes)
    {
        var lines = processes.Find(null).Select(p => (p.CommandLine ?? "").Replace('/', '\\')).Where(l => l.Length > 0).ToList();
        return instances.Where(i =>
        {
            // the folder itself or something in it, not one whose name only starts the same
            var named = new Regex(Regex.Escape(i.Dir.TrimEnd('\\')) + @"(?![^\\""'\s])", RegexOptions.IgnoreCase);
            return lines.Any(named.IsMatch);
        }).Select(i => i.Id).ToList();
    }

    private static List<string> DataDirs(string registry, Action<string> log)
    {
        var dirs = new List<string>();
        try
        {
            var file = new FileInfo(registry);
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return dirs;
            using var stream = new FileStream(registry, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("instances", out var instances) ||
                instances.ValueKind != JsonValueKind.Array) return dirs;
            foreach (var instance in instances.EnumerateArray())
                if (instance.ValueKind == JsonValueKind.Object && instance.TryGetProperty("userDataDir", out var dir) &&
                    dir.ValueKind == JsonValueKind.String && dir.GetString() is { Length: > 0 } path) dirs.Add(path);
        }
        // only the file's name: the message of a parse error may quote what it holds
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"The Cockpit instance list {Path.GetFileName(registry)} could not be read.");
        }
        return dirs;
    }

    // a full path on a fixed drive of this computer with no junction or link anywhere along it; else null
    private static string? LocalNoLinkFolder(string path, Func<string, bool> isFixedDrive)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0')) return null;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path));
        if (full.Length < 3 || full[1] != ':' || !isFixedDrive(full[..3])) return null;
        for (var at = full; at is not null && at.Length > 3; at = Path.GetDirectoryName(at))
            if (!RealFolder(at)) return null;
        return full;
    }

    private static bool RealFolder(string path)
    {
        try
        {
            var folder = new DirectoryInfo(path);
            return folder.Exists && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static bool FixedDrive(string root)
    {
        try { return new DriveInfo(root).DriveType == DriveType.Fixed; }
        catch (Exception ex) when (ex is IOException or ArgumentException) { return false; }
    }
}

// the instances' own transcripts; Codex instances are Codex homes like any other
public static partial class StorageInventory
{
    /// <summary>
    /// One session per transcript of an instance's projects folder, kept apart from the usual chats even when an id is the
    /// same in both.
    /// </summary>
    private static List<StorageSession> CockpitClaude(IReadOnlyList<StorageClaudeRoot> profiles, Scan scan)
    {
        var sessions = new List<StorageSession>();
        foreach (var profile in profiles.Where(p => CockpitInstances.IsCockpit(p.Id)))
        {
            var transcripts = Transcripts(profile.SessionRoot, scan.Ct);
            scan.Expect("claude", transcripts.Count);
            foreach (var (cli, file, folder) in transcripts)
            {
                if (scan.Ct.IsCancellationRequested) break;
                var b = new Builder("claude", cli, profile.Id) { Source = "CLI" };
                b.Profile(profile.Id, profile.Name);
                AddTranscript(b, file, folder, scan);
                b.Flags = b.Flags with { Trimmable = file is not null };
                if (b.AltTitle is null && cli.Length >= 8) b.AltTitle = "Chat " + cli[..8];
                b.ActivityFromParts();
                sessions.Add(b.Build());
                scan.Step("claude");
            }
        }
        return sessions;
    }
}
