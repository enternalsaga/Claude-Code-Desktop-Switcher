using System.Globalization;
using System.Text.Json;
using Switcher.Core;

namespace Switcher;

/// <summary>
/// "-Export sizes &lt;file&gt;" (UI-50D): every chat and local archive with its size, as JSON for DiskAtlas. Reads this computer
/// only and writes nothing but that file.
/// </summary>
public static class SizesExport
{
    private sealed record Item(string Harness, string Category, bool Compacted, string Profile, string Id, string Title, long Bytes,
        long DiskBytes, string Path, string? LastActivity);

    private sealed record Document(int Schema, string GeneratedAt, IReadOnlyList<Item> Items, int SkippedRemote);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static int Run(string file) => Run(file, StorageEndpoints.Here, OnRemoteDrive, Program.LogError);

    public static int Run(string file, Func<StorageContext> context, Func<string, bool> remote, Action<string> log)
    {
        try
        {
            var target = Path.GetFullPath(file);
            if (!Directory.Exists(Path.GetDirectoryName(target))) throw new DirectoryNotFoundException("The folder of the file does not exist.");
            var document = Read(context(), remote);
            var temp = target + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(document, Json));
                File.Move(temp, target, overwrite: true);
            }
            finally { File.Delete(temp); }
            return 0;
        }
        catch (Exception ex) // whatever went wrong, the caller gets exit 1 and the log says why
        {
            log($"-Export sizes {file}: {ex.Message}");
            return 1;
        }
    }

    private static Document Read(StorageContext c, Func<string, bool> remote)
    {
        var skipped = 0;
        // a place on a remote drive is left out before anything looks at it
        bool Local(string path)
        {
            if (!remote(path)) return true;
            skipped++;
            return false;
        }

        var all = c.Roots();
        var roots = all with
        {
            ClaudeProjects = Local(all.ClaudeProjects) ? all.ClaudeProjects : "",
            ClaudeProfiles = all.ClaudeProfiles.Where(p => Local(p.SessionRoot)).ToList(),
            CodexHomes = all.CodexHomes.Where(h => Local(h.Home)).ToList(),
            AgyDirs = all.AgyDirs.Where(h => Local(h.Home)).ToList(),
            GeminiTmp = Local(all.GeminiTmp) ? all.GeminiTmp : "",
        };
        // the app's cache is read, never written: it spares opening every transcript again
        var sessions = StorageInventory.Get(roots, ScanCache.Load(c.CachePath), folderTotals: false).Sessions;
        // a session that is only a database row (a Codex thread without its file) takes no disk space of its own
        var items = sessions.Where(s => s.Parts.Any(p => p.Kind != "row")).AsParallel().AsOrdered().Select(Of).ToList();
        if (c.Target() is { Kind: "local" } archive && Local(archive.Path)) items.AddRange(Archives(archive.Path));
        return new(1, c.Clock().ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture), items, skipped);
    }

    private static Item Of(StorageSession s)
    {
        var main = s.Parts.FirstOrDefault(p => p.Role is "transcript" or "rollout" or "conversation-db" or "conversation-pb")
                   ?? s.Parts.First(p => p.Kind != "row");
        var (disk, compacted) = (0L, false);
        foreach (var part in s.Parts)
        {
            var on = OnDisk(part);
            (disk, compacted) = (disk + on.Bytes, compacted || on.Compacted);
        }
        return new(s.Harness, s.Harness == "gemini" ? "gemini" : "chat", compacted, string.Join(", ", s.Profiles.Select(p => p.Name)), s.Key,
            s.Title, s.Bytes, disk, main.Path, Utc(s.LastActivity));
    }

    private static IEnumerable<Item> Archives(string folder)
    {
        var store = new LocalArchiveStore(folder, "");
        foreach (var row in store.List())
        {
            FileInfo zip;
            try { zip = new FileInfo(store.Fetch(row, "")); }
            catch (StorageException) { continue; } // the index points outside the store
            if (!zip.Exists) continue;
            var on = OnDisk(zip.FullName, zip.Length);
            yield return new(row.Harness, "archive", on.Compacted, "", zip.Name, row.Title.Length > 0 ? row.Title : row.Key, zip.Length,
                on.Bytes, zip.FullName, Utc(row.LastActivity));
        }
    }

    private static string? Utc(long? milliseconds) => milliseconds is { } at
        ? DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
        : null;

    private static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

    // what a part takes on the volume, and whether Compact (UI-50B) has been over any of it
    private static (long Bytes, bool Compacted) OnDisk(StoragePart part)
    {
        if (part.Kind == "file") return OnDisk(part.Path, part.Bytes);
        if (part.Kind != "dir") return (part.Bytes, false);
        try
        {
            var (bytes, compacted) = (0L, false);
            foreach (var file in new DirectoryInfo(part.Path).EnumerateFiles("*", Deep))
            {
                var on = OnDisk(file.FullName, file.Length);
                (bytes, compacted) = (bytes + on.Bytes, compacted || on.Compacted);
            }
            return (bytes, compacted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (part.Bytes, false); }
    }

    // a file that cannot be asked (gone meanwhile) keeps the size the inventory saw
    private static (long Bytes, bool Compacted) OnDisk(string path, long length)
    {
        try { return (StorageCompact.DiskBytes(path), StorageCompact.IsCompacted(path)); }
        catch (IOException) { return (length, false); }
    }

    /// <summary>A network share or mapped drive, or a Google Drive volume: reading it would go over the network.</summary>
    public static bool OnRemoteDrive(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        if (Path.GetPathRoot(path) is not { Length: > 0 } root) return false;
        try
        {
            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Network
                   || drive.DriveType == DriveType.Fixed && drive.VolumeLabel == "Google Drive";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }
}
