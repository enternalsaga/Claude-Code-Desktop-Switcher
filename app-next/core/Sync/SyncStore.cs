using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

public sealed record SyncStateEntry(string LastBundleId, string LocalChatId, string Harness, string ProfileId, double? LocalActivityAtSync);

/// <summary>The chat a pushed bundle was made from.</summary>
public sealed record SyncPushChat(string ChatId, string Title, double? Activity, string ProfileId, string? ParentId = null);

public sealed record SyncCatalogItem(SyncRow Row, string Title, string MachineName, CwdRef? Cwd);

/// <summary>
/// The sync folder on Drive (Harness.Sync.Store.ps1): sync.json, encrypted bundles, one index per machine, and this machine's
/// state in <paramref name="switcherHome"/>. Every file on Drive has one writer (the machine whose id is in its name), and
/// everything read from there is checked before use. A passphrase or a key is never logged.
/// </summary>
public sealed class SyncStore(string root, SyncSettings settings, string switcherHome, Action<string>? log = null, int retryDelayMs = 200)
{
    private const int MaxManifest = 1 << 20;
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Indented = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    private readonly SyncFiles files = new(retryDelayMs);

    public string Root => root;
    private string StatePath => Path.Combine(switcherHome, "sync-state.json");
    private string IndexPath(string machineId) => Path.Combine(root, "index", machineId + ".jsonl");

    // ---- sync.json ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The first machine creates sync.json; later ones check the passphrase against it. Throws sync-invalid, sync-conflict or
    /// wrong-passphrase. <paramref name="minIterations"/> keeps a lowered copy on Drive from weakening the key.
    /// </summary>
    public SyncKdf Initialize(string passphrase, int iterations = SyncCrypto.DefaultIterations, int minIterations = SyncCrypto.DefaultIterations)
    {
        Directory.CreateDirectory(root);
        var main = Path.Combine(root, "sync.json");
        JsonObject? doc = null;
        if (File.Exists(main))
        {
            doc = ReadJson(main);
            if (doc is null || Text(doc["format"]) != "harness-sync" || Text(doc["version"]) != "1" || doc["kdf"] is not JsonObject)
                throw new SyncException("sync-invalid: sync.json is not a Harness sync file.");
        }
        foreach (var copy in Directory.GetFiles(root, "sync (*).json"))
            if (ReadJson(copy)?["kdf"] is JsonObject other && (doc is null || Text(other["salt"]) != Text(doc["kdf"]!["salt"])))
                throw new SyncException($"sync-conflict: '{Path.GetFileName(copy)}' was made by another machine at the same time as sync.json. " +
                    "Keep one of them, delete the other, then set up sync again.");
        if (doc is not null)
        {
            var found = Kdf((JsonObject)doc["kdf"]!);
            try { SyncCrypto.Salt(found); }
            catch (SyncException) { throw new SyncException("sync-invalid: sync.json holds a damaged key record."); }
            if (found.Iterations < minIterations)
                throw new SyncException($"sync-invalid: sync.json asks for only {found.Iterations} key rounds (at least {minIterations} are required).");
            SyncCrypto.GetKey(passphrase, found);
            return found;
        }
        var kdf = SyncCrypto.NewKdf(passphrase, iterations);
        var made = new JsonObject
        {
            ["format"] = "harness-sync", ["version"] = 1,
            ["kdf"] = new JsonObject { ["salt"] = kdf.Salt, ["iterations"] = kdf.Iterations, ["keyCheck"] = kdf.KeyCheck },
        };
        files.WriteText(main, made.ToJsonString(Indented), noClobber: true);
        return kdf;
    }

    /// <summary>The key record of sync.json, or null when the folder has none.</summary>
    public SyncKdf? ReadKdf()
    {
        var main = Path.Combine(root, "sync.json");
        return File.Exists(main) && ReadJson(main)?["kdf"] is JsonObject kdf ? Kdf(kdf) : null;
    }

    private static SyncKdf Kdf(JsonObject kdf) => new(Text(kdf["salt"]),
        long.TryParse(Text(kdf["iterations"]), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0, Text(kdf["keyCheck"]));

    // null: not there or not a JSON object. A lock that outlasts the retries is thrown.
    private JsonObject? ReadJson(string path)
    {
        string text;
        try { text = files.ReadText(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        try
        {
            var node = JsonNode.Parse(text) as JsonObject;
            _ = node?.Count;
            return node;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return null; }
    }

    private static string Text(JsonNode? node) => node?.ToString() ?? "";

    // ---- state ------------------------------------------------------------------------------------------------------------

    private JsonObject StateDocument()
    {
        if (!File.Exists(StatePath)) return [];
        if (ReadJson(StatePath) is { } doc) return doc;
        log?.Invoke("The sync state file is damaged; starting from an empty state.");
        return [];
    }

    /// <summary>What this machine last synced, by chat key.</summary>
    public Dictionary<string, SyncStateEntry> State()
    {
        var map = new Dictionary<string, SyncStateEntry>(Same);
        foreach (var (key, value) in StateDocument())
            if (value is JsonObject e)
                map[key] = new SyncStateEntry(Text(e["lastBundleId"]), Text(e["localChatId"]), Text(e["harness"]), Text(e["profileId"]),
                    double.TryParse(Text(e["localActivityAtSync"]), CultureInfo.InvariantCulture, out var at) ? at : null);
        return map;
    }

    public void SetState(string chatKey, SyncStateEntry entry)
    {
        var doc = StateDocument();
        var existing = doc.Select(p => p.Key).FirstOrDefault(k => Same.Equals(k, chatKey));
        doc[existing ?? chatKey] = new JsonObject
        {
            ["lastBundleId"] = entry.LastBundleId, ["localChatId"] = entry.LocalChatId, ["harness"] = entry.Harness, ["profileId"] = entry.ProfileId,
            ["localActivityAtSync"] = entry.LocalActivityAtSync is { } at ? Number(at) : null,
        };
        files.WriteText(StatePath, doc.ToJsonString(Indented));
    }

    // a whole number is written without a decimal point, as PowerShell compares and keeps it
    private static JsonNode Number(double value) => value == Math.Floor(value) && Math.Abs(value) < 9e15 ? (long)value : value;

    // ---- what Drive holds ---------------------------------------------------------------------------------------------------

    private List<SyncRow> IndexRows(string machineId)
    {
        var path = IndexPath(machineId);
        var rows = new List<SyncRow>();
        if (!File.Exists(path)) return rows;
        var bad = new List<int>();
        var lines = files.ReadText(path).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            if (SyncRow.Parse(lines[i].TrimEnd('\r'), machineId) is { } row) rows.Add(row);
            else bad.Add(i + 1);
        }
        if (bad.Count > 0) log?.Invoke($"Skipped {bad.Count} bad line(s) in {Path.GetFileName(path)}: line {string.Join(", ", bad)}.");
        return rows;
    }

    // files whose name is a machine id: tmp files and "name (1)" copies are not
    private IEnumerable<(string Path, string Id)> MachineFiles(string folder, string extension)
    {
        var dir = new DirectoryInfo(Path.Combine(root, folder));
        foreach (var file in SafeScan.Files(dir, "*" + extension))
            if (Regex.Match(file.Name, @"\A(" + SyncRow.GuidPattern + ")" + Regex.Escape(extension) + @"\z", RegexOptions.IgnoreCase) is { Success: true } m)
                yield return (file.FullName, m.Groups[1].Value);
    }

    /// <summary>Every valid row of every machine's index.</summary>
    public List<SyncRow> AllRows() => MachineFiles("index", ".jsonl").SelectMany(f => IndexRows(f.Id)).ToList();

    public Dictionary<string, string> MachineNames()
    {
        var names = new Dictionary<string, string>(Same);
        foreach (var (path, id) in MachineFiles("machines", ".json"))
            if (ReadJson(path)?["name"] is JsonValue v && v.TryGetValue<string>(out var name))
                names[id] = Regex.Replace(name, "[\\x00-\\x1f]", "");
        return names;
    }

    /// <summary>One entry per chat: the version with the latest activity from any machine, newest first.</summary>
    public List<SyncCatalogItem> Catalog(byte[] key)
    {
        var names = MachineNames();
        var all = AllRows();
        // a version that another one names as its predecessor was replaced on purpose, even when its activity is later
        var replaced = all.Where(r => !string.IsNullOrEmpty(r.PreviousBundleId)).Select(r => $"{r.ChatKey}|{r.PreviousBundleId}").ToHashSet(Same);
        return all.Where(r => !replaced.Contains($"{r.ChatKey}|{r.BundleId}"))
            .GroupBy(r => r.ChatKey, Same)
            .Select(g => g.OrderByDescending(r => r.LastActivityAt).ThenByDescending(r => r.PushedAt, Same).First())
            .OrderByDescending(r => r.LastActivityAt)
            .Select(r =>
            {
                var title = r.ChatKey;
                try { title = SyncCrypto.DecryptString(r.TitleEnc, key); }
                catch (SyncException) { }
                return new SyncCatalogItem(r, title, names.GetValueOrDefault(r.MachineId, r.MachineId), Folder(r.ProjectEnc, key));
            }).ToList();
    }

    // null for an older line, and for one that does not decrypt or read
    private static CwdRef? Folder(string encrypted, byte[] key)
    {
        if (encrypted.Length == 0) return null;
        try
        {
            return JsonNode.Parse(SyncCrypto.DecryptString(encrypted, key)) is JsonObject cwd
                ? new CwdRef(cwd["absolute"]?.ToString(), cwd["root"]?.ToString(), cwd["relative"]?.ToString()) : null;
        }
        catch (Exception ex) when (ex is SyncException or JsonException or ArgumentException) { return null; }
    }

    /// <summary>The bundle file of a row; throws bundle-path-invalid for a path that is not one under bundles.</summary>
    public string BundlePath(string relative)
    {
        if (!SyncRow.IsBundlePath(relative)) throw new SyncException("bundle-path-invalid");
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', '\\')));
        var bundles = Path.GetFullPath(Path.Combine(root, "bundles")).TrimEnd('\\') + "\\";
        return full.StartsWith(bundles, StringComparison.OrdinalIgnoreCase) ? full : throw new SyncException("bundle-path-invalid");
    }

    // ---- push ---------------------------------------------------------------------------------------------------------------

    // only manifest.json is read, and never more than 1 MiB of it
    private static (string BundleId, string ChatKey, JsonObject Source, string? ContentSha256) ReadManifest(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("manifest.json");
        if (entry is null || entry.Length > MaxManifest) throw new SyncException("bundle-invalid: no usable manifest.json");
        var buffer = new byte[MaxManifest + 1];
        int length;
        using (var stream = entry.Open()) length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length > MaxManifest) throw new SyncException("bundle-invalid: manifest.json is too large");
        try
        {
            var m = JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, length)) as JsonObject;
            if (m is null || Text(m["format"]) != "harness-bundle" || !SyncRow.IsGuid(Text(m["bundleId"])))
                throw new SyncException("bundle-invalid: not a Harness bundle");
            return (Text(m["bundleId"]), Text(m["chatKey"]), m["source"] as JsonObject ?? [], m["lineage"]?["contentSha256"]?.ToString());
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new SyncException("bundle-invalid: not a Harness bundle");
        }
    }

    private static string IndexText(IEnumerable<SyncRow> rows) => string.Concat(rows.Select(r => r.Json.ToJsonString(Compact) + "\n"));

    private void WriteMachineFile(SyncMachine machine, IEnumerable<SyncRow> rows)
    {
        var doc = new JsonObject
        {
            ["name"] = machine.Name, ["lastSeen"] = Now(),
            ["harnesses"] = new JsonArray([.. rows.Select(r => r.Harness).Distinct(Same).Order(Same).Select(h => (JsonNode?)h)]),
            ["pathRoots"] = new JsonObject(settings.PathRoots().Select(r => KeyValuePair.Create<string, JsonNode?>(r.Key, r.Value))),
        };
        files.WriteText(Path.Combine(root, "machines", machine.Id + ".json"), doc.ToJsonString(Indented));
    }

    private static string Now() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

    /// <summary>
    /// Encrypts the bundle into bundles\, adds its row to this machine's index, then updates the machine file and the state.
    /// Throws bundle-invalid before anything is written.
    /// </summary>
    public SyncRow Push(string bundlePath, byte[] key, SyncPushChat chat, string? previousBundleId = null)
    {
        var (bundleId, chatKey, source, contentSha) = ReadManifest(bundlePath);
        if (!SyncRow.IsChatKey(chatKey)) throw new SyncException($"bundle-invalid: unsafe chat key '{chatKey}'");
        var harness = chatKey.Split(':')[0];
        var machine = settings.Machine();
        var relative = $"bundles/{harness}/{chatKey.Replace(':', '_')}/{bundleId}.hbundle.zip.enc";
        var destination = BundlePath(relative);
        var work = Directory.CreateTempSubdirectory("harness-sync-").FullName;
        try
        {
            var encrypted = Path.Combine(work, "out.enc"); // encrypted here, so Drive only ever sees the finished file
            SyncCrypto.EncryptFile(bundlePath, encrypted, key);
            files.Copy(encrypted, destination, noClobber: true);
        }
        finally { TryDelete(work); }

        var state = State();
        var activity = chat.Activity ?? (double.TryParse(Text(source["lastActivityAt"]), CultureInfo.InvariantCulture, out var a) ? a : null);
        var title = Text(source["title"]);
        var row = new SyncRow(new JsonObject
        {
            ["bundleId"] = bundleId, ["chatKey"] = chatKey,
            ["previousBundleId"] = !string.IsNullOrEmpty(previousBundleId) ? previousBundleId : state.GetValueOrDefault(chatKey)?.LastBundleId,
            ["contentSha256"] = contentSha, ["harness"] = harness, ["titleEnc"] = SyncCrypto.EncryptString(title.Length > 0 ? title : chat.Title, key),
            ["lastActivityAt"] = source["lastActivityAt"]?.DeepClone() ?? (activity is { } at ? Number(at) : null), ["path"] = relative,
            ["size"] = new FileInfo(destination).Length, ["sha256"] = files.Sha256(destination), ["machineId"] = machine.Id, ["pushedAt"] = Now(),
        });
        // what the Drive page groups and nests by; added only when there is something, so an older reader sees extra fields at most
        var parent = !string.IsNullOrEmpty(chat.ParentId) ? chat.ParentId : source["parentChatId"]?.ToString();
        if (!string.IsNullOrEmpty(parent))
        {
            // a chat pulled as a new one has another id here than on Drive
            var parentKey = state.FirstOrDefault(s => Same.Equals(s.Value.LocalChatId, parent) && Same.Equals(s.Value.Harness, harness)).Key ?? $"{harness}:{parent}";
            if (SyncRow.IsChatKey(parentKey)) row.Json["parentChatKey"] = parentKey;
        }
        if (source["cwd"] is JsonObject cwd && !string.IsNullOrEmpty(cwd["absolute"]?.ToString()))
            row.Json["projectEnc"] = SyncCrypto.EncryptString(cwd.ToJsonString(Compact), key);
        var rows = IndexRows(machine.Id).Append(row).ToList();
        files.WriteText(IndexPath(machine.Id), IndexText(rows));
        WriteMachineFile(machine, rows);
        SetState(chatKey, new SyncStateEntry(bundleId, chat.ChatId, harness, chat.ProfileId, activity));
        return row;
    }

    // ---- pull ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Copies the .enc to temp (Drive may still be downloading it), checks its sha256 and MAC and decrypts it. The caller
    /// removes the result with <see cref="RemoveReceived"/>. Throws bundle-path-invalid, bundle-missing, sha-mismatch or mac-mismatch.
    /// </summary>
    public string Receive(SyncRow row, byte[] key)
    {
        var full = BundlePath(row.Path);
        if (!Regex.IsMatch(row.Sha256, @"\A[0-9a-f]{64}\z", RegexOptions.IgnoreCase) || !SyncRow.IsGuid(row.BundleId))
            throw new SyncException("bundle-path-invalid");
        if (!File.Exists(full)) throw new SyncException("bundle-missing");
        var work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"harness-sync-{Guid.NewGuid():N}")).FullName;
        var done = false;
        try
        {
            var encrypted = Path.Combine(work, "in.enc");
            var ok = false;
            for (var attempt = 1; attempt <= 3 && !ok; attempt++)
            {
                files.CopyShared(full, encrypted);
                ok = files.Sha256(encrypted).Equals(row.Sha256, StringComparison.OrdinalIgnoreCase);
                if (!ok && attempt < 3) Thread.Sleep(retryDelayMs); // Drive may still be updating the file
            }
            if (!ok) throw new SyncException("sha-mismatch");
            var zip = Path.Combine(work, row.BundleId + ".hbundle.zip");
            SyncCrypto.DecryptFile(encrypted, zip, key);
            File.Delete(encrypted);
            done = true;
            return zip;
        }
        finally { if (!done) TryDelete(work); }
    }

    /// <summary>Deletes what <see cref="Receive"/> returned with its temp folder; any other path is left alone.</summary>
    public static void RemoveReceived(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (folder is not null && Regex.IsMatch(Path.GetFileName(folder), @"\Aharness-sync-[0-9a-f]{32}\z") &&
            Same.Equals(Path.GetDirectoryName(folder), Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\')))
            TryDelete(folder);
    }

    private static void TryDelete(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>new, update, same or diverged: only a chat that has not moved since the last sync may be updated in place.</summary>
    public static string Divergence(SyncRow row, bool hasLocalChat, double? localActivity, IReadOnlyDictionary<string, SyncStateEntry> state)
    {
        if (!hasLocalChat) return "new";
        var s = state.GetValueOrDefault(row.ChatKey);
        if (s is null) return "diverged";
        if (Same.Equals(row.BundleId, s.LastBundleId)) return "same";
        return s.LocalActivityAtSync is { } at && localActivity is { } now && now <= at ? "update" : "diverged";
    }

    // ---- cleanup ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Keeps the newest versions of each chat among this machine's own rows. The index is rewritten first, so it never points
    /// at a file that is gone. Other machines' files are never touched.
    /// </summary>
    public void RemoveOld(int keep = 3)
    {
        var machine = settings.Machine();
        var rows = IndexRows(machine.Id);
        var others = AllRows().Where(r => !Same.Equals(r.MachineId, machine.Id));
        var drops = SyncRow.Drops(rows, others, keep);
        var dropped = drops.Select(r => r.BundleId).ToHashSet(Same);
        var text = IndexText(rows.Where(r => !dropped.Contains(r.BundleId)));
        var index = IndexPath(machine.Id);
        if (!File.Exists(index) || files.ReadText(index) != text) files.WriteText(index, text);
        foreach (var row in drops)
        {
            try
            {
                var file = BundlePath(row.Path);
                if (File.Exists(file)) File.Delete(file);
                var folder = Path.GetDirectoryName(file)!;
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke($"Could not remove an old bundle: {ex.Message}"); }
        }
    }
}
