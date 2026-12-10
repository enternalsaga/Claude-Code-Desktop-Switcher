using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>One archive of a store. Entry is the path inside a local folder; DrivePath and ZipSha256 belong to Drive rows.</summary>
public sealed record ArchiveRow(string Key, string Harness, string Title, long Bytes, long ZipBytes, long? LastActivity, string ArchivedAt,
    string MachineId, string ArchiveId, string Sha256, string Entry = "", string DrivePath = "", string ZipSha256 = "", string MachineName = "");

/// <summary>Where verified archives are kept.</summary>
public interface IArchiveStore
{
    /// <summary>Newest first.</summary>
    IReadOnlyList<ArchiveRow> List(bool allMachines = false);

    /// <summary>Stores the zip, reads the stored copy back and only then indexes it; throws and leaves nothing behind otherwise.</summary>
    string Put(BuiltArchive archive, StorageSession session, string workDir, Action<string>? placed = null);

    /// <summary>The zip of a row, downloaded into <paramref name="tempDir"/> when it is not a local file.</summary>
    string Fetch(ArchiveRow row, string tempDir);

    /// <summary>Drops the row of a restored archive; no zip is deleted.</summary>
    void Forget(ArchiveManifest manifest, ArchiveRow? row);
}

/// <summary>A folder on this computer: &lt;folder&gt;\&lt;harness&gt;\&lt;yyyy-MM&gt;\*.harchive.zip and archive-index.jsonl.</summary>
public sealed class LocalArchiveStore(string folder, string machineId, Func<DateTimeOffset>? clock = null, Action<string>? log = null)
    : IArchiveStore
{
    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;
    private string Index => Path.Combine(folder, "archive-index.jsonl");

    /// <summary>Where the archives of this month are, and the files that go beside them.</summary>
    public string MonthFolder(string harness) => Path.Combine(folder, harness, Now.LocalDateTime.ToString("yyyy-MM"));

    private List<JsonObject> Rows()
    {
        var rows = new List<JsonObject>();
        if (!File.Exists(Index)) return rows;
        foreach (var line in File.ReadAllLines(Index, ArchiveFile.Utf8).Where(l => l.Trim().Length > 0))
        {
            JsonObject? row = null;
            try { row = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { }
            if (row is not null && ArchiveFile.KeyShape().IsMatch(ArchiveFile.Text(row, "key"))) rows.Add(row);
            else log?.Invoke("A line of the archive index is damaged and was skipped.");
        }
        return rows;
    }

    private void Write(IReadOnlyList<JsonObject> rows) =>
        WriteText(Index, rows.Count == 0 ? "" : string.Join('\n', rows.Select(r => r.ToJsonString(ArchiveFile.Compact))) + "\n");

    /// <summary>Whole file or nothing: a temp file beside the target, then a rename over it.</summary>
    internal static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(temp, text, ArchiveFile.Utf8);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    public IReadOnlyList<ArchiveRow> List(bool allMachines = false) => Rows()
        .Select(r => new ArchiveRow(ArchiveFile.Text(r, "key"), ArchiveFile.Text(r, "harness"), ArchiveFile.Text(r, "title"),
            ArchiveFile.Number(r, "bytes") ?? 0, ArchiveFile.Number(r, "zipBytes") ?? 0, ArchiveFile.Number(r, "lastActivity"),
            ArchiveFile.Text(r, "archivedAt"), ArchiveFile.Text(r, "machineId"), ArchiveFile.Text(r, "archiveId"), ArchiveFile.Text(r, "sha256"),
            ArchiveFile.Text(r, "entry")))
        .OrderByDescending(r => r.ArchivedAt, StringComparer.OrdinalIgnoreCase).ToList();

    public string Put(BuiltArchive archive, StorageSession session, string workDir, Action<string>? placed = null)
    {
        var month = Now.LocalDateTime.ToString("yyyy-MM");
        var dir = MonthFolder(session.Harness);
        Directory.CreateDirectory(dir);
        var name = $"{ArchiveFile.KeySafe(session.Key)}.{archive.Manifest.ArchiveId}.harchive.zip";
        var final = Path.Combine(dir, name);
        // an older archive of the session is never overwritten
        if (File.Exists(final)) throw new StorageException("archive-exists: an archive with this id is already in the store.");
        var temp = $"{final}.tmp-{Guid.NewGuid():N}";
        try
        {
            File.Copy(archive.ZipPath, temp);
            if (ArchiveFile.Sha256(temp) != archive.Sha256) throw new StorageException("store-verify-failed: the copy in the store is not the archive that was built.");
            File.Move(temp, final);
        }
        finally { File.Delete(temp); }
        try
        {
            placed?.Invoke(final);
            var again = ArchiveFile.Read(final);
            if (!again.Verified || ArchiveFile.Sha256(final) != archive.Sha256)
                throw new StorageException($"store-verify-failed: the stored archive does not verify ({again.Reason}).");
            var row = new JsonObject
            {
                ["key"] = session.Key, ["harness"] = session.Harness, ["title"] = session.Title, ["bytes"] = session.Bytes,
                ["zipBytes"] = new FileInfo(final).Length, ["lastActivity"] = session.LastActivity, ["archivedAt"] = Now.UtcDateTime.ToString("o"),
                ["machineId"] = machineId, ["entry"] = $"{session.Harness}/{month}/{name}", ["sha256"] = archive.Sha256,
                ["archiveId"] = archive.Manifest.ArchiveId,
            };
            Write([.. Rows(), row]);
            return final;
        }
        catch
        {
            File.Delete(final);
            throw;
        }
    }

    public string Fetch(ArchiveRow row, string tempDir)
    {
        var zip = Path.Combine(folder, row.Entry.Replace('/', '\\'));
        return StorageGuard.PathAllowed(zip, [folder]) ? zip : throw new StorageException("restore-refused: the index row points outside the store.");
    }

    public void Forget(ArchiveManifest manifest, ArchiveRow? row)
    {
        var rows = Rows();
        var kept = rows.Where(r => ArchiveFile.Text(r, "key") != manifest.Key || (row?.Entry is { Length: > 0 } entry
            ? ArchiveFile.Text(r, "entry") != entry
            : manifest.ArchiveId.Length == 0 || ArchiveFile.Text(r, "archiveId") != manifest.ArchiveId)).ToList();
        if (kept.Count != rows.Count) Write(kept);
    }
}
