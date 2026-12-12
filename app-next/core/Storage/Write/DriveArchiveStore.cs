using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// Encrypted archives on Drive (Storage.DriveArchive.ps1): archives\&lt;machine&gt;\&lt;harness&gt;\*.harchive.zip.enc and one index
/// per machine. Only the machine in the name writes a file, and everything read from Drive is checked first. The title in
/// the index is encrypted.
/// </summary>
public sealed partial class DriveArchiveStore(string syncRoot, string machineId, byte[] key, Func<IReadOnlyDictionary<string, string>>? machineNames = null,
    Action<string>? log = null, Func<DateTimeOffset>? clock = null, int retryDelayMs = 200) : IArchiveStore
{
    private const string Guid8 = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";

    [GeneratedRegex(@"\A" + Guid8 + @"\z")]
    private static partial Regex MachineShape();

    [GeneratedRegex(@"\Aarchives/" + Guid8 + @"/[a-z][a-z0-9]{0,31}/[A-Za-z0-9_.-]{1,170}\.harchive\.zip\.enc\z")]
    private static partial Regex PathShape();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z")]
    private static partial Regex Hash();

    private readonly SyncFiles files = new(retryDelayMs);

    /// <summary>The sync folder the archives are written under.</summary>
    public string Root => syncRoot;

    private static string RelPath(string machine, string harness, string sessionKey, string archiveId) =>
        $"archives/{machine}/{harness}/{ArchiveFile.KeySafe(sessionKey)}{(archiveId.Length > 0 ? "." + archiveId : "")}.harchive.zip.enc";

    private static bool KeyOk(string sessionKey, string harness) =>
        ArchiveFile.KeyShape().IsMatch(sessionKey) && !sessionKey.Contains("..") && sessionKey.Split(':')[0] == harness;

    private static bool ArchiveIdOk(string archiveId) => archiveId.Length == 0 || Regex.IsMatch(archiveId, @"\A\d{8}T\d{9}\z");

    private string Resolve(string relPath)
    {
        if (!PathShape().IsMatch(relPath) || relPath.Contains("..")) throw new StorageException("archive-path-invalid");
        var full = Path.GetFullPath(Path.Combine(syncRoot, relPath.Replace('/', '\\')));
        var root = Path.GetFullPath(Path.Combine(syncRoot, "archives")).TrimEnd('\\') + '\\';
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : throw new StorageException("archive-path-invalid");
    }

    // a row of one machine's index; the path must be the one its machine, harness and key give
    private static ArchiveRow? Row(string line, string machine)
    {
        JsonObject? r;
        try { r = JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { return null; }
        if (r is null || ArchiveFile.Text(r, "machineId") != machine) return null;
        string Of(string name) => ArchiveFile.Text(r, name);
        var (sessionKey, harness, archiveId) = (Of("key"), Of("harness"), r["archiveId"]?.ToString() ?? "");
        if (!KeyOk(sessionKey, harness) || !Regex.IsMatch(harness, @"\A[a-z][a-z0-9]{0,31}\z") || !Hash().IsMatch(Of("sha256")) || !Hash().IsMatch(Of("zipSha256"))) return null;
        if (ArchiveFile.Number(r, "bytes") is not >= 0 || ArchiveFile.Number(r, "zipBytes") is not >= 0 || ArchiveFile.Number(r, "lastActivity") is not >= 0) return null;
        if (r["titleEnc"] is not JsonValue title || !title.TryGetValue<string>(out var titleEnc) || Of("archivedAt").Length == 0 || !ArchiveIdOk(archiveId)) return null;
        if (Of("path") != RelPath(machine, harness, sessionKey, archiveId)) return null;
        return new ArchiveRow(sessionKey, harness, titleEnc, ArchiveFile.Number(r, "bytes")!.Value, ArchiveFile.Number(r, "zipBytes")!.Value,
            ArchiveFile.Number(r, "lastActivity"), Of("archivedAt"), machine, archiveId, Of("sha256"), DrivePath: Of("path"), ZipSha256: Of("zipSha256"));
    }

    private string IndexPath(string machine) => Path.Combine(syncRoot, "archives", machine + ".jsonl");

    private string[] Lines(string machine) => File.Exists(IndexPath(machine))
        ? files.ReadText(IndexPath(machine)).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToArray()
        : [];

    // lines this code does not understand (torn, or written by a newer app) are kept
    private void WriteIndex(IReadOnlyList<string> lines) =>
        files.WriteText(IndexPath(machineId), lines.Count == 0 ? "" : string.Join('\n', lines) + "\n");

    private void AssertOwn()
    {
        if (!MachineShape().IsMatch(machineId)) throw new StorageException("machine-id-invalid");
    }

    public IReadOnlyList<ArchiveRow> List(bool allMachines = false)
    {
        SyncCrypto.AssertKey(key);
        var folder = Path.Combine(syncRoot, "archives");
        var machines = new List<string>();
        if (!allMachines) machines.Add(MachineShape().IsMatch(machineId) ? machineId : throw new StorageException("machine-id-invalid"));
        else if (Directory.Exists(folder))
            // skips temp files and "name (1).jsonl"
            machines.AddRange(Directory.GetFiles(folder, "*.jsonl").Select(Path.GetFileNameWithoutExtension).Where(n => MachineShape().IsMatch(n!))!);
        var names = machineNames?.Invoke();
        var rows = new List<ArchiveRow>();
        foreach (var machine in machines)
        {
            var bad = 0;
            foreach (var line in Lines(machine))
            {
                if (Row(line, machine) is not { } row)
                {
                    bad++;
                    continue;
                }
                var title = row.Key;
                try { title = SyncCrypto.DecryptString(row.Title, key); }
                catch (Exception ex) when (ex is SyncException or FormatException) { }
                var name = names is not null && names.TryGetValue(machine.ToLowerInvariant(), out var known) ? known : machine;
                rows.Add(row with { Title = Regex.Replace(title, "[\\x00-\\x1f]", " "), MachineName = name });
            }
            if (bad > 0) log?.Invoke($"Skipped {bad} bad line(s) in {machine}.jsonl.");
        }
        return rows.OrderByDescending(r => r.ArchivedAt, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public string Put(BuiltArchive archive, StorageSession session, string workDir, Action<string>? placed = null)
    {
        SyncCrypto.AssertKey(key);
        AssertOwn();
        if (!KeyOk(session.Key, session.Harness)) throw new StorageException($"archive-key-invalid: unsafe session key '{session.Key}'");
        var archiveId = archive.Manifest.ArchiveId;
        var rel = RelPath(machineId, session.Harness, session.Key, ArchiveIdOk(archiveId) ? archiveId : throw new StorageException("archive-path-invalid"));
        var full = Resolve(rel);
        if (File.Exists(full)) throw new StorageException("archive-exists: an archive with this id is already on Drive.");
        Directory.CreateDirectory(workDir);
        var encrypted = Path.Combine(workDir, Guid.NewGuid().ToString("N") + ".enc");
        try
        {
            // encrypted here, so Drive only ever sees the finished file
            SyncCrypto.EncryptFile(archive.ZipPath, encrypted, key);
            files.Copy(encrypted, full, noClobber: true);
        }
        finally { File.Delete(encrypted); }
        var json = new JsonObject
        {
            ["key"] = session.Key, ["harness"] = session.Harness, ["archiveId"] = archiveId, ["titleEnc"] = SyncCrypto.EncryptString(session.Title, key),
            ["bytes"] = session.Bytes, ["zipBytes"] = new FileInfo(archive.ZipPath).Length, ["lastActivity"] = session.LastActivity ?? 0,
            ["archivedAt"] = (clock?.Invoke() ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("o"), ["machineId"] = machineId, ["path"] = rel,
            ["sha256"] = files.Sha256(full), ["zipSha256"] = archive.Sha256,
        };
        var line = json.ToJsonString(ArchiveFile.Compact);
        WriteIndex([.. Lines(machineId), line]);
        var row = Row(line, machineId) ?? throw new StorageException("archive-key-invalid: the index row is not valid");
        // read back: sha of the .enc, MAC, sha of the zip, the zip itself
        var receive = Path.Combine(workDir, "recv-" + Guid.NewGuid().ToString("N"));
        try
        {
            placed?.Invoke(full);
            var got = Fetch(row, receive);
            var again = ArchiveFile.Read(got);
            if (!again.Verified || ArchiveFile.Sha256(got) != archive.Sha256) throw new StorageException($"store-verify-failed: the copy on Drive does not verify ({again.Reason}).");
        }
        catch (Exception ex)
        {
            var why = ex.Message.StartsWith("store-verify-failed", StringComparison.Ordinal)
                ? ex.Message : $"store-verify-failed: the copy on Drive could not be read back ({ex.Message})";
            try { Remove(row); }
            catch (Exception remove) when (remove is IOException or UnauthorizedAccessException) { why += " (the damaged copy on Drive could not be removed)"; }
            throw new StorageException(why);
        }
        finally
        {
            if (Directory.Exists(receive)) Directory.Delete(receive, true);
        }
        return rel;
    }

    public string Fetch(ArchiveRow row, string tempDir)
    {
        SyncCrypto.AssertKey(key);
        var full = Resolve(row.DrivePath);
        // the zip is named from the key, so the key must be one this path could belong to
        if (!ArchiveFile.KeyShape().IsMatch(row.Key) || row.Key.Contains("..") || !ArchiveIdOk(row.ArchiveId) || !Hash().IsMatch(row.Sha256)
            || row.DrivePath != RelPath(row.DrivePath.Split('/')[1], row.Key.Split(':')[0], row.Key, row.ArchiveId))
            throw new StorageException("archive-path-invalid");
        if (!File.Exists(full)) throw new StorageException("archive-missing");
        Directory.CreateDirectory(tempDir);
        var work = Path.Combine(tempDir, "work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var encrypted = Path.Combine(work, "in.enc");
            var matches = false;
            for (var attempt = 1; attempt <= 3 && !matches; attempt++)
            {
                files.CopyShared(full, encrypted);
                matches = ArchiveFile.Sha256(encrypted) == row.Sha256;
                if (!matches && attempt < 3) Thread.Sleep(retryDelayMs); // Drive may still be updating the file
            }
            if (!matches) throw new StorageException("sha-mismatch: the archive on Drive is not the file the index describes.");
            var plain = Path.Combine(work, "plain.zip");
            try { SyncCrypto.DecryptFile(encrypted, plain, key); }
            catch (SyncException) { throw new StorageException("wrong-key: the archive could not be decrypted with this key (wrong passphrase, or the file is damaged)."); }
            if (Hash().IsMatch(row.ZipSha256) && ArchiveFile.Sha256(plain) != row.ZipSha256) throw new StorageException("sha-mismatch: the decrypted zip does not match the index.");
            var zip = Path.Combine(tempDir, $"{ArchiveFile.KeySafe(row.Key)}{(row.ArchiveId.Length > 0 ? "." + row.ArchiveId : "")}.harchive.zip");
            File.Move(plain, zip, true);
            return zip;
        }
        finally { Directory.Delete(work, true); }
    }

    /// <summary>Deletes one of this machine's archives: the index first, so it never points at a file that is gone.</summary>
    public void Remove(ArchiveRow row)
    {
        AssertOwn();
        var full = Resolve(row.DrivePath);
        if (row.DrivePath.Split('/')[1] != machineId) throw new StorageException("not-own-machine: archives on Drive are deleted only by the machine that owns them.");
        if (!KeyOk(row.Key, row.Harness) || !ArchiveIdOk(row.ArchiveId) || row.DrivePath != RelPath(machineId, row.Harness, row.Key, row.ArchiveId))
            throw new StorageException("archive-path-invalid");
        WriteIndex(Lines(machineId).Where(l => Row(l, machineId)?.DrivePath != row.DrivePath).ToList());
        if (File.Exists(full)) File.Delete(full);
        var folder = Path.GetDirectoryName(full)!;
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    // a restored archive stays on Drive and in the index
    public void Forget(ArchiveManifest manifest, ArchiveRow? row) { }

    /// <summary>
    /// For a restore from another machine: the folder roots of that machine matched by name with the roots of this one, as
    /// path there to path here; roots that are equal or missing on either side are left out.
    /// </summary>
    public Dictionary<string, string> PathMap(string otherMachine, IReadOnlyDictionary<string, string> here)
    {
        if (!MachineShape().IsMatch(otherMachine)) throw new StorageException("machine-id-invalid");
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var document = Path.Combine(syncRoot, "machines", otherMachine + ".json");
        JsonObject? roots = null;
        try { roots = File.Exists(document) ? JsonNode.Parse(files.ReadText(document))?["pathRoots"] as JsonObject : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        foreach (var (name, value) in roots ?? [])
        {
            var there = value?.ToString() ?? "";
            if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_-]+\z") || !SyncSettings.IsAbsolutePath(there)) continue;
            var mine = here.FirstOrDefault(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
            var clean = there.Length > 3 ? there.TrimEnd('\\') : there;
            if (mine is not null && !clean.Equals(mine, StringComparison.OrdinalIgnoreCase)) map[clean] = mine;
        }
        return map;
    }
}
