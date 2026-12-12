using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

public sealed record ArchivePart(string Role, string OriginalPath, string Rel, string Entry, long Size, string Sha256, string ProfileId,
    long MtimeUtcTicks);

/// <summary>archive.json of a harness archive, as both apps write it.</summary>
public sealed record ArchiveManifest(string ArchiveId, string Key, string Harness, string Id, string? Cwd, IReadOnlyList<ArchivePart> Parts,
    JsonObject Restore);

public sealed record ArchiveRead(ArchiveManifest? Manifest, string Reason)
{
    public bool Verified => Manifest is not null;
}

public sealed record BuiltArchive(string ZipPath, string Sha256, ArchiveManifest Manifest);

public sealed record ArchiveLimits(long MaxBytes = 4L << 30, int MaxEntries = 20000, long MaxManifestBytes = 16 << 20);

/// <summary>The zip of one session (Storage.Archive.ps1): files/0001.. plus archive.json, read back before it gets its name.</summary>
public static partial class ArchiveFile
{
    internal static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal static readonly UTF8Encoding Utf8 = new(false);

    [GeneratedRegex(@"\A[a-z][a-z0-9]{0,31}:[A-Za-z0-9_.-]{1,128}\z")]
    internal static partial Regex KeyShape();

    public static string NewId(DateTimeOffset now) => now.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff", System.Globalization.CultureInfo.InvariantCulture);

    public static string KeySafe(string key) => key.Replace(':', '_');

    // the name Create gives a zip it is still writing
    [GeneratedRegex(@"\.harchive\.zip\.tmp-[0-9a-f]{32}\z")]
    private static partial Regex TempZip();

    /// <summary>Removes the half-written zips a crash left in our work folder (cleanup_partials of archive.py); nothing else.</summary>
    public static int RemoveStaleTemps(string workDir)
    {
        if (!Directory.Exists(workDir)) return 0;
        var removed = 0;
        foreach (var path in Directory.GetFiles(workDir).Where(p => TempZip().IsMatch(p)))
        {
            try
            {
                File.Delete(path);
                removed++;
            }
            // still being written: it is not stale
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return removed;
    }

    public static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    // where a file sits relative to the root it is restored under
    private static string Rel(StoragePart part, string file)
    {
        static string Leaf(string path) => Path.GetFileName(path);
        var folder = part.Path.TrimEnd('\\');
        switch (part.Role)
        {
            case "transcript" or "prior-transcript": return Leaf(Path.GetDirectoryName(file)!) + '\\' + Leaf(file);
            case "cli-dir" or "prior-cli-dir": return Leaf(Path.GetDirectoryName(folder)!) + '\\' + Leaf(folder) + file[folder.Length..];
            case "profile-meta":
                var meta = Regex.Match(file, @"\\claude-code-sessions\\(.+)\z", RegexOptions.IgnoreCase);
                return meta.Success ? meta.Groups[1].Value : throw new StorageException("archive-source-invalid: not a chat file of a profile: " + file);
            case "brain": return @"brain\" + Leaf(folder) + file[folder.Length..];
            case "rollout":
                var rollout = Regex.Match(file, @"\\(sessions\\\d{4}\\\d{2}\\\d{2}\\[^\\]+|archived_sessions\\[^\\]+)\z", RegexOptions.IgnoreCase);
                return rollout.Success ? rollout.Groups[1].Value : throw new StorageException("archive-source-invalid: not a rollout under sessions: " + file);
        }
        return part.Role.StartsWith("conversation-", StringComparison.OrdinalIgnoreCase)
            ? @"conversations\" + Leaf(file) : throw new StorageException($"archive-source-invalid: unknown part '{part.Role}'");
    }

    private static List<(StoragePart Part, FileInfo File)> Files(StorageSession session)
    {
        var list = new List<(StoragePart, FileInfo)>();
        foreach (var part in session.Parts.Where(p => p.Kind != "row"))
        {
            if (part.Kind == "dir")
            {
                if (!Directory.Exists(part.Path)) throw new StorageException("archive-source-missing: the folder is gone: " + part.Path);
                list.AddRange(StorageGuard.Files(part.Path).Select(f => (part, f)));
            }
            else
                list.Add((part, File.Exists(part.Path) ? new FileInfo(part.Path) : throw new StorageException("archive-source-missing: the file is gone: " + part.Path)));
        }
        return list;
    }

    private static JsonObject RestoreInfo(StorageSession session)
    {
        var first = session.Profiles.Count > 0 ? session.Profiles[0].Id : "";
        switch (session.Harness)
        {
            case "claude":
                return new() { ["claude"] = new JsonObject { ["profiles"] = new JsonArray([.. session.Profiles.Select(p => new JsonObject { ["profileId"] = p.Id, ["name"] = p.Name })]) } };
            case "codex":
                var row = new JsonObject
                {
                    ["id"] = session.Id, ["title"] = session.Title, ["cwd"] = session.Cwd ?? "", ["lastActivity"] = session.LastActivity,
                    ["created"] = session.Created, ["archived"] = session.Is.CodexArchived,
                };
                return new() { ["codex"] = new JsonObject { ["profileId"] = first, ["threadsRow"] = row } };
            case "antigravity":
                var database = session.Parts.FirstOrDefault(p => p.Role.StartsWith("conversation-", StringComparison.OrdinalIgnoreCase))
                    ?? throw new StorageException("archive-source-invalid: this Antigravity conversation has no database file.");
                return new()
                {
                    ["antigravity"] = new JsonObject
                    {
                        ["profileId"] = first, ["dataDir"] = Path.GetDirectoryName(Path.GetDirectoryName(database.Path)), ["id"] = session.Id,
                    },
                };
            default: throw new StorageException($"archive-unsupported: {session.Harness} sessions cannot be archived.");
        }
    }

    /// <summary>Free bytes for this user where <paramref name="folder"/> is or will be; null when Windows does not say.</summary>
    public static long? FreeBytes(string folder)
    {
        // the folder may not be made yet
        for (var at = Path.GetFullPath(folder); at is not null; at = Path.GetDirectoryName(at))
            if (Directory.Exists(at)) return GetDiskFreeSpaceEx(at, out var free, out _, out _) ? (long)free : null;
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceEx(string folder, out ulong freeToCaller, out ulong total, out ulong free);

    // a zip of JSONL is far smaller than the chat, so a quarter of its bytes is room enough (archive.py)
    private static void AssertRoom(long bytes, string?[] folders, Func<string, long?> freeBytes)
    {
        var need = (bytes + 3) / 4;
        foreach (var folder in folders)
            if (folder is not null && freeBytes(folder) is { } free && free < need)
                throw new StorageException($"archive-low-space: {free / 1048576.0:N1} MB free at {folder}, and {need / 1048576.0:N1} MB are needed to archive this chat.");
    }

    /// <summary>Builds &lt;outDir&gt;\&lt;key&gt;.&lt;archiveId&gt;.harchive.zip. Changes nothing it archives.</summary>
    /// <param name="storeFolder">Where the zip will be kept, when that is a folder: it needs the room too.</param>
    public static BuiltArchive Create(StorageSession session, string outDir, string machineId, string archiveId, DateTimeOffset now,
        ArchiveLimits? limits = null, Func<string, long?>? freeBytes = null, string? storeFolder = null)
    {
        limits ??= new ArchiveLimits();
        var restore = RestoreInfo(session);
        var files = Files(session);
        var total = files.Sum(f => f.File.Length);
        if (total > limits.MaxBytes)
            throw new StorageException($"archive-too-large: {total / 1073741824.0:N1} GB is over the {limits.MaxBytes / 1073741824.0:N1} GB limit for one archive.");
        if (files.Count > limits.MaxEntries) throw new StorageException($"archive-too-large: {files.Count} files is over the limit of {limits.MaxEntries} for one archive.");
        AssertRoom(total, [outDir, storeFolder], freeBytes ?? FreeBytes);
        Directory.CreateDirectory(outDir);
        var final = Path.Combine(outDir, $"{KeySafe(session.Key)}.{archiveId}.harchive.zip");
        var tmp = final + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                var parts = new JsonArray();
                var number = 0;
                var buffer = new byte[81920];
                foreach (var (part, file) in files)
                {
                    var name = $"files/{++number:0000}";
                    long size = 0;
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var written = file.LastWriteTimeUtc.Ticks;
                    using (var source = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    // not SmallestSize: over 3x slower than Fastest on JSONL, and no smaller than this
                    using (var target = zip.CreateEntry(name, CompressionLevel.Optimal).Open())
                        for (int read; (read = source.Read(buffer)) > 0; size += read)
                        {
                            sha.AppendData(buffer, 0, read);
                            target.Write(buffer, 0, read);
                        }
                    parts.Add(new JsonObject
                    {
                        ["role"] = part.Role, ["originalPath"] = file.FullName, ["rel"] = Rel(part, file.FullName), ["entry"] = name, ["size"] = size,
                        ["sha256"] = Convert.ToHexStringLower(sha.GetHashAndReset()), ["kind"] = "file", ["profileId"] = part.ProfileId,
                        ["mtimeUtcTicks"] = written,
                    });
                }
                var manifest = new JsonObject
                {
                    ["format"] = "harness-archive", ["version"] = 1, ["archiveId"] = archiveId, ["key"] = session.Key, ["harness"] = session.Harness,
                    ["id"] = session.Id, ["title"] = session.Title, ["cwd"] = session.Cwd ?? "", ["lastActivity"] = session.LastActivity,
                    ["archivedAt"] = now.UtcDateTime.ToString("o"), ["machineId"] = machineId, ["parts"] = parts, ["restore"] = restore,
                };
                using var writer = new StreamWriter(zip.CreateEntry("archive.json").Open(), Utf8);
                writer.Write(manifest.ToJsonString(Compact));
            }
            var check = Read(tmp, limits);
            if (!check.Verified) throw new StorageException($"archive-verify-failed: the new archive does not read back correctly ({check.Reason}).");
            File.Move(tmp, final, true);
            return new BuiltArchive(final, Sha256(final), check.Manifest!);
        }
        finally { File.Delete(tmp); }
    }

    /// <summary>Checks a zip against its own archive.json. A bad archive is not an exception: Reason says why.</summary>
    public static ArchiveRead Read(string zipPath, ArchiveLimits? limits = null)
    {
        limits ??= new ArchiveLimits();
        static ArchiveRead Fail(string why) => new(null, why);
        if (!File.Exists(zipPath)) return Fail("the archive file is missing");
        try
        {
            ZipArchive zip;
            try { zip = ZipFile.OpenRead(zipPath); }
            catch (InvalidDataException) { return Fail("not a valid zip file"); }
            using var open = zip;
            if (zip.Entries.Count > limits.MaxEntries + 1) return Fail("too many entries");
            var manifestEntry = zip.GetEntry("archive.json");
            if (manifestEntry is null || manifestEntry.Length > limits.MaxManifestBytes) return Fail("archive.json is missing or too large");
            JsonNode? node;
            using (var reader = new StreamReader(manifestEntry.Open(), Utf8)) node = JsonNode.Parse(reader.ReadToEnd());
            if (node is not JsonObject m || Text(m, "format") != "harness-archive" || Number(m, "version") != 1 || m["parts"] is not JsonArray rows)
                return Fail("not a harness archive");
            var key = Text(m, "key");
            if (!KeyShape().IsMatch(key)) return Fail("the session key is not valid");
            var parts = new List<ArchivePart>();
            var listed = new HashSet<string>();
            long declared = 0;
            foreach (var row in rows)
            {
                if (row is not JsonObject p || !Regex.IsMatch(Text(p, "entry"), @"\Afiles/\d{1,6}\z") || !Regex.IsMatch(Text(p, "sha256"), @"\A[0-9a-f]{64}\z")
                    || Number(p, "size") is not >= 0 || !listed.Add(Text(p, "entry")))
                    return Fail("a part of the manifest is not valid");
                var size = Number(p, "size")!.Value;
                declared += size;
                if (declared > limits.MaxBytes) return Fail("larger than the limit for one archive");
                parts.Add(new ArchivePart(Text(p, "role"), Text(p, "originalPath"), Text(p, "rel"), Text(p, "entry"), size, Text(p, "sha256"),
                    Text(p, "profileId"), Number(p, "mtimeUtcTicks") ?? 0));
            }
            if (zip.Entries.FirstOrDefault(e => e.FullName != "archive.json" && !listed.Contains(e.FullName)) is { } extra)
                return Fail("an entry the manifest does not list: " + extra.FullName);
            foreach (var part in parts)
            {
                var entry = zip.GetEntry(part.Entry);
                if (entry is null) return Fail("entry missing: " + part.Entry);
                if (entry.Length != part.Size) return Fail("size differs: " + part.Entry);
                using var stream = entry.Open();
                if (Convert.ToHexStringLower(SHA256.HashData(stream)) != part.Sha256) return Fail("sha256 differs: " + part.Entry);
            }
            return new(new ArchiveManifest(Text(m, "archiveId"), key, Text(m, "harness"), Text(m, "id"), Text(m, "cwd"), parts,
                m["restore"] as JsonObject ?? []), "");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            return Fail("the archive could not be read: " + ex.Message);
        }
    }

    internal static string Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    internal static long? Number(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;
}
