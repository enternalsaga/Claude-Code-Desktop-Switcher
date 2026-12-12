using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>What one chat became: when it will be deleted for good.</summary>
public sealed record Quarantined(IReadOnlyList<string> Paths, DateTimeOffset PurgeAfter);

public sealed partial class QuarantineStore
{
    private const FileAttributes Cloud = FileAttributes.Offline | (FileAttributes)0x40000 /* recall on open */ | (FileAttributes)0x400000 /* recall on data access */;

    /// <summary>One run folder for a batch of chats: each item gets the next number of it.</summary>
    public sealed class Batch(DateTimeOffset at)
    {
        public string RunId { get; } = $"sj-{at.UtcDateTime:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        private int last;
        public int Next() => ++last;
    }

    public Batch NewBatch() => new(probes.Clock());

    /// <summary>"" when every part of this chat can be quarantined, else why not. Reads only.</summary>
    public string Preview(IReadOnlyList<string> paths)
    {
        try
        {
            foreach (var path in Outermost(paths)) Inspect(path);
            return "";
        }
        catch (StorageException ex) { return ex.Message; }
    }

    /// <summary>
    /// Renames every path of one chat into the quarantine as one group. All or nothing: a rename that fails (something is
    /// open in another program) puts back what was already moved. <paramref name="group"/> is one id per chat.
    /// </summary>
    public Quarantined Move(Batch batch, string group, string label, IReadOnlyList<string> paths)
    {
        lock (gate)
        {
            var now = probes.Clock();
            var purgeAfter = now + Retention;
            // everything is checked before anything moves
            var items = Outermost(paths).Select(path => (Path: path, Found: Inspect(path))).ToList();
            var moved = new List<(string Source, string Item, string Manifest)>();
            try
            {
                foreach (var (path, found) in items)
                {
                    var root = EnsureRoot(path);
                    var run = Path.Combine(root, batch.RunId);
                    var number = batch.Next();
                    var item = Path.Combine(run, number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    var manifest = item + ".json";
                    Directory.CreateDirectory(Extended(item));
                    Write(manifest, new JsonObject
                    {
                        ["schema"] = 1,
                        ["source"] = OurSource,
                        ["group"] = group,
                        ["label"] = label,
                        ["originalPath"] = path,
                        ["bytes"] = found.Bytes,
                        ["quarantinedAt"] = Stamp(now),
                        ["purgeAfter"] = Stamp(purgeAfter),
                        ["runId"] = batch.RunId,
                        ["longCount"] = found.LongCount,
                        ["volumeSerial"] = found.Serial,
                    });
                    var target = Path.Combine(item, Path.GetFileName(path));
                    if (Rename(path, target) is not 0 and var error)
                    {
                        Drop(item, manifest);
                        throw Refused(RenameFailure(path, error));
                    }
                    moved.Add((path, item, manifest));
                    probes.Log($"quarantine: moved {path} to {item} (group {group})");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var stuck = Undo(moved);
                var why = ex is StorageException ? ex.Message : $"quarantine-refused: {ex.Message}";
                throw new StorageException(stuck.Count == 0 ? why : $"{why} Not put back, restore it from Quarantine: {string.Join(", ", stuck)}");
            }
            return new([.. items.Select(i => i.Path)], purgeAfter);
        }
    }

    private List<string> Undo(List<(string Source, string Item, string Manifest)> moved)
    {
        var stuck = new List<string>();
        foreach (var (source, item, manifest) in Enumerable.Reverse(moved))
        {
            if (Rename(Path.Combine(item, Path.GetFileName(source)), source) is not 0 and var error)
            {
                // the manifest stays, so that the item can still be restored
                probes.Log($"quarantine: {source} could not be put back (error {error}); it is still in {item}");
                stuck.Add(source);
                continue;
            }
            Drop(item, manifest);
        }
        return stuck;
    }

    // the manifest and the empty folders of an item that holds nothing any more
    private void Drop(string item, string manifest)
    {
        try
        {
            File.Delete(Extended(manifest));
            Directory.Delete(Extended(item));
            var run = Path.GetDirectoryName(item)!;
            if (!Directory.EnumerateFileSystemEntries(Extended(run)).Any()) Directory.Delete(Extended(run));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { probes.Log($"quarantine: {item} was not tidied up: {ex.Message}"); }
    }

    private string EnsureRoot(string path)
    {
        var root = Path.GetFullPath(probes.RootFor(path)).TrimEnd('\\');
        try
        {
            var info = new DirectoryInfo(Extended(root));
            if (!info.Exists)
            {
                info.Create();
                info.Attributes |= FileAttributes.Hidden;
            }
            else if (IsLink(info.Attributes)) throw Refused($"quarantineUnavailable: {root} is a junction or link");
        }
        catch (Exception ex) when (ex is not StorageException && ex is IOException or UnauthorizedAccessException)
        {
            throw Refused($"quarantineUnavailable: {root} cannot be created ({ex.Message})");
        }
        return root;
    }

    private sealed record Found(long Bytes, int LongCount, ulong Serial);

    // fail-closed: what cannot be looked at is refused
    private Found Inspect(string path)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            // the item and every parent, from the drive down: nothing through a link or a cloud folder
            var chain = new Stack<string>();
            for (var at = full; at is not null; at = Path.GetDirectoryName(at)) chain.Push(at);
            foreach (var element in chain)
            {
                var attributes = File.GetAttributes(Extended(element));
                if (IsLink(attributes)) throw Refused($"{element} is a junction or link");
                if ((attributes & Cloud) != 0) throw Refused($"{element} is only in the cloud");
            }
            foreach (var cloud in probes.CloudRoots().Where(c => c.Length > 0).Select(c => Path.GetFullPath(c).TrimEnd('\\')))
                if (Within(full, cloud) || Within(cloud, full)) throw Refused($"{full} is in a OneDrive or cloud folder ({cloud})");
            var root = Path.GetFullPath(probes.RootFor(full)).TrimEnd('\\');
            if (Within(full, root) || Within(root, full)) throw Refused($"{full} is the quarantine itself");
            var serial = probes.VolumeSerial(full) ?? throw Refused($"the volume of {full} could not be read");
            var there = root;
            while (!Directory.Exists(there)) there = Path.GetDirectoryName(there) ?? throw Refused($"quarantineUnavailable: {root} is on no drive");
            if (probes.VolumeSerial(there) != serial) throw Refused($"{full} is not on the volume of {root}");
            var (bytes, longCount) = Measure(full);
            return new(bytes, longCount, serial);
        }
        catch (Exception ex) when (ex is not StorageException) { throw Refused($"{path} could not be checked ({ex.Message})"); }
    }

    // LongCount as DiskAtlas counts it: paths of 260 characters or more
    private static (long Bytes, int LongCount) Measure(string full)
    {
        var longCount = full.Length >= 260 ? 1 : 0;
        if (!Directory.Exists(Extended(full))) return (new FileInfo(Extended(full)).Length, longCount);
        long bytes = 0;
        var todo = new Stack<DirectoryInfo>([new DirectoryInfo(Extended(full))]);
        while (todo.Count > 0)
            foreach (var entry in todo.Pop().EnumerateFileSystemInfos())
            {
                var shown = entry.FullName[4..];
                if (IsLink(entry.Attributes)) throw Refused($"{shown} is a junction or link");
                if ((entry.Attributes & Cloud) != 0) throw Refused($"{shown} is only in the cloud");
                if (shown.Length >= 260) longCount++;
                if (entry is DirectoryInfo folder) todo.Push(folder);
                else bytes += ((FileInfo)entry).Length;
            }
        return (bytes, longCount);
    }

    // a part inside another part moves with it
    private static List<string> Outermost(IReadOnlyList<string> paths)
    {
        var full = paths.Select(p => Path.GetFullPath(p).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return full.Where(p => !full.Any(other => other.Length < p.Length && Within(p, other))).ToList();
    }

    private static bool Within(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    private static StorageException Refused(string why) =>
        new(why.StartsWith("quarantine", StringComparison.Ordinal) ? "quarantine-refused: " + why + "." : $"quarantine-refused: cannot be quarantined, {why}.");

    private static string RenameFailure(string path, int error) => error switch
    {
        5 or 32 or 33 => $"inUse: {path} is open in another program (or access is denied), so nothing of this chat was moved",
        17 => $"{path} is on another volume",
        _ => $"{path} could not be moved (Windows error {error})",
    };
}
