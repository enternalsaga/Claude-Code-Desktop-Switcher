using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>One archive to put back: a row of the store, or a zip file with the key it should hold.</summary>
public sealed record RestoreEntry(string Key, ArchiveRow? Row = null, string? ZipPath = null);

public sealed record RestoreResult(string Key, bool Ok, string Reason, IReadOnlyList<string> Warnings, IReadOnlyList<string> Restored);

public sealed record RestoreFile(ArchivePart Part, string Destination);

public sealed record RestorePlan(IReadOnlyList<RestoreFile> Files, IReadOnlyList<string> Warnings);

/// <summary>
/// Puts archived sessions back (Invoke-StorageRestore). A zip from elsewhere is hostile: nothing is written unless it
/// verifies and every destination is a path of the shape its role has, inside a folder of sessions.
/// </summary>
public sealed class StorageRestore(StorageRoots roots, StorageMachine machine)
{
    public IReadOnlyList<RestoreResult> Restore(IReadOnlyList<RestoreEntry> entries, IArchiveStore store, StorageRunning? running = null,
        IReadOnlyDictionary<string, string>? pathMap = null, IProgress<CoreProgress>? progress = null, CancellationToken cancel = default)
    {
        var results = new List<RestoreResult>();
        var map = pathMap ?? new Dictionary<string, string>();
        foreach (var entry in entries)
        {
            if (cancel.IsCancellationRequested) break;
            progress?.Report(new CoreProgress(results.Count, entries.Count, "Restoring"));
            results.Add(One(entry, store, running ?? new StorageRunning(), map));
        }
        return results;
    }

    private RestoreResult One(RestoreEntry entry, IArchiveStore store, StorageRunning running, IReadOnlyDictionary<string, string> map)
    {
        var temp = Path.Combine(Path.GetTempPath(), "harness-restore-" + Guid.NewGuid().ToString("N"));
        var written = new List<string>();
        var warnings = new List<string>();
        var key = entry.Key;
        try
        {
            var zipPath = entry.ZipPath ?? store.Fetch(entry.Row ?? throw new StorageException("restore-refused: there is nothing to restore from."), temp);
            var read = ArchiveFile.Read(zipPath);
            var manifest = read.Manifest ?? throw new StorageException($"restore-verify-failed: the archive does not verify ({read.Reason}).");
            if (key.Length > 0 && key != manifest.Key) throw new StorageException("restore-refused: the archive is for another session than the one asked for.");
            key = manifest.Key;
            var plan = Plan(manifest, map, running);
            using (var zip = ZipFile.OpenRead(zipPath))
                foreach (var file in plan.Files)
                    if (Write(zip, file, map)) written.Add(file.Destination);
            warnings.AddRange(plan.Warnings);
            if (manifest.Harness == "codex")
            {
                if (machine.CodexRpc is { } rpc) rpc(CodexHome(manifest), "thread/read", manifest.Id);
                else warnings.Add("The rollout is back; Codex has not been asked to pick it up yet.");
            }
            store.Forget(manifest, entry.Row);
            return new(key, true, "", warnings, written);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(key, false, ex.Message, warnings, written);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static string Text(ArchiveManifest manifest, string harness, string name) =>
        manifest.Restore[harness] is System.Text.Json.Nodes.JsonObject o ? ArchiveFile.Text(o, name) : "";

    private StorageHome? CodexProfile(ArchiveManifest manifest) =>
        roots.CodexHomes.FirstOrDefault(h => h.Id.Equals(Text(manifest, "codex", "profileId"), StringComparison.OrdinalIgnoreCase))
            // a chat of a Cockpit instance never lands in another home
            ?? (CockpitInstances.IsCockpit(Text(manifest, "codex", "profileId")) ? null : roots.CodexHomes.FirstOrDefault());

    // the instance a Claude chat was archived from: its transcripts go back there, not to ~\.claude
    private StorageClaudeRoot? CockpitOf(ArchiveManifest manifest)
    {
        if (manifest.Harness != "claude" || manifest.Restore["claude"]?["profiles"] is not System.Text.Json.Nodes.JsonArray profiles) return null;
        var id = profiles.OfType<System.Text.Json.Nodes.JsonObject>().Select(p => ArchiveFile.Text(p, "profileId")).FirstOrDefault(CockpitInstances.IsCockpit);
        if (id is null) return null;
        return roots.ClaudeProfiles.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? throw new StorageException("restore-refused: the Cockpit instance of this archive is not known on this machine.");
    }

    private string CodexHome(ArchiveManifest manifest) => CodexProfile(manifest)?.Home ?? throw new StorageException("restore-refused: no CODEX_HOME is known.");

    public static string MapPath(string path, IReadOnlyDictionary<string, string> map)
    {
        foreach (var (from, to) in map)
        {
            var root = from.TrimEnd('\\');
            if (path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + '\\', StringComparison.OrdinalIgnoreCase))
                return to.TrimEnd('\\') + path[root.Length..];
        }
        return path;
    }

    // the relative path has the shape its role gives, and carries the session's own id where it has one
    private const string GuidShape = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";

    public static bool ShapeOk(string role, string rel, string id)
    {
        if (rel.Split('\\').Any(s => s is "" or "." or "..")) return false;
        const string name = "[A-Za-z0-9._-]+", file = "[^\\\\/:*?\"<>|]+";
        var i = id.Length > 0 ? Regex.Escape(id) : name;
        // an earlier transcript of the chat has an id of its own
        var shape = role switch
        {
            "prior-transcript" => $@"\A{name}\\{GuidShape}\.jsonl\z",
            "prior-cli-dir" => $@"\A{name}\\{GuidShape}(\\{file})+\z",
            "transcript" => $@"\A{name}\\{i}\.jsonl\z",
            "cli-dir" => $@"\A{name}\\{i}(\\{file})+\z",
            "profile-meta" => $@"\A{file}\\{file}\\local_{name}\.json\z",
            "rollout" => $@"\Asessions\\\d{{4}}\\\d{{2}}\\\d{{2}}\\rollout-{name}\.jsonl(\.zst)?\z|\Aarchived_sessions\\rollout-{name}\.jsonl(\.zst)?\z",
            "brain" => $@"\Abrain\\{i}(\\{file})+\z",
            _ when role.StartsWith("conversation-", StringComparison.Ordinal) => $@"\Aconversations\\{i}\.(db|pb)(-wal|-shm)?\z",
            _ => null,
        };
        return shape is not null && Regex.IsMatch(rel, shape, RegexOptions.IgnoreCase);
    }

    /// <summary>Where every file goes on this machine, decided before anything is written.</summary>
    public RestorePlan Plan(ArchiveManifest manifest, IReadOnlyDictionary<string, string> map, StorageRunning running)
    {
        if (manifest.Harness == "gemini") throw new StorageException("restore-refused: Gemini CLI is no longer supported.");
        var warnings = new List<string>();
        var used = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var missing = new HashSet<string>();
        var cwd = manifest.Cwd ?? "";
        var newCwd = MapPath(cwd, map);
        var codexHome = manifest.Harness == "codex" ? CodexHome(manifest) : null;
        string? agyRoot = null;
        if (manifest.Harness == "antigravity")
        {
            var id = Text(manifest, "antigravity", "profileId");
            var dataDir = Text(manifest, "antigravity", "dataDir");
            var home = roots.AgyDirs.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? roots.AgyDirs.FirstOrDefault(d => d.Home.Equals(dataDir, StringComparison.OrdinalIgnoreCase))
                ?? throw new StorageException("restore-refused: the Antigravity data folder of this archive is not known on this machine.");
            agyRoot = home.Home;
            used[home.Id] = home.Name;
        }
        string?[] allowed = [roots.ClaudeProjects, .. roots.ClaudeProfiles.Select(p => p.SessionRoot), codexHome, agyRoot];
        var cockpit = CockpitOf(manifest);
        if (cockpit is not null) used[cockpit.Id] = cockpit.Name;
        var files = new List<RestoreFile>();
        foreach (var part in manifest.Parts)
        {
            var rel = part.Rel;
            if (rel.Length == 0 || rel[0] is '\\' or '/' || rel.Contains(':') || rel.Contains('\0') || !ShapeOk(part.Role, rel, manifest.Id))
                throw new StorageException("restore-refused: unsafe path in the archive: " + rel);
            string? root;
            switch (part.Role)
            {
                case "transcript" or "cli-dir" or "prior-transcript" or "prior-cli-dir":
                    root = cockpit?.SessionRoot ?? roots.ClaudeProjects;
                    if (newCwd != cwd && rel.Contains('\\')) rel = Regex.Replace(newCwd, "[^A-Za-z0-9]", "-") + rel[rel.IndexOf('\\')..];
                    break;
                case "profile-meta":
                    var profile = roots.ClaudeProfiles.FirstOrDefault(p => p.Id.Equals(part.ProfileId, StringComparison.OrdinalIgnoreCase));
                    if (profile is null)
                    {
                        profile = roots.ClaudeProfiles.FirstOrDefault(p => p.IsDefault) ?? throw new StorageException("restore-refused: no profile to restore into.");
                        if (missing.Add(part.ProfileId))
                            warnings.Add($"The profile '{part.ProfileId}' no longer exists, so its file was restored into '{profile.Name}' (Default).");
                    }
                    root = profile.SessionRoot;
                    used[profile.Id] = profile.Name;
                    break;
                case "rollout":
                    root = codexHome;
                    var archived = Regex.Match(rel, @"\Aarchived_sessions\\rollout-(\d{4})-(\d{2})-(\d{2})T[^\\]*\z", RegexOptions.IgnoreCase);
                    if (archived.Success) rel = $@"sessions\{archived.Groups[1].Value}\{archived.Groups[2].Value}\{archived.Groups[3].Value}\{Path.GetFileName(rel)}";
                    break;
                default:
                    root = agyRoot;
                    break;
            }
            if (root is null) throw new StorageException($"restore-refused: unexpected part '{part.Role}'");
            var destination = Path.Combine(root, rel);
            if (!StorageGuard.PathAllowed(destination, allowed)) throw new StorageException("restore-refused: the path would leave the session folders: " + rel);
            StorageGuard.AssertIsolated(destination, "restore-refused");
            files.Add(new RestoreFile(part, destination));
        }
        if (manifest.Harness == "claude" && StorageGuard.CliBlockReason(newCwd, running.CliCwds ?? []) is { Length: > 0 } why)
            throw new StorageException("restore-refused: " + why);
        var open = running.Of(manifest.Harness);
        var busy = used.Where(u => open.Contains(u.Key, StringComparer.OrdinalIgnoreCase)).Select(u => u.Value).ToList();
        return busy.Count == 0 ? new RestorePlan(files, warnings)
            : throw new StorageException($"restore-refused: close {string.Join(", ", busy)} first: its app is running.");
    }

    // a temp file beside the destination, checked, then moved into place; other content in the way is kept as .bak-<time>
    private bool Write(ZipArchive zip, RestoreFile file, IReadOnlyDictionary<string, string> map)
    {
        var (part, destination) = file;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = $"{destination}.tmp-{Guid.NewGuid():N}";
        try
        {
            var entry = zip.GetEntry(part.Entry) ?? throw new StorageException("restore-verify-failed: entry missing: " + part.Entry);
            using (var input = entry.Open())
            using (var output = File.Create(temp))
                input.CopyTo(output);
            if (ArchiveFile.Sha256(temp) != part.Sha256) throw new StorageException($"restore-verify-failed: {part.Entry} does not match its sha256.");
            if (part.Role == "profile-meta" && map.Count > 0)
            {
                // the folders inside the chat file are JSON strings: backslashes are doubled
                var text = File.ReadAllText(temp, ArchiveFile.Utf8);
                foreach (var (from, to) in map)
                {
                    var pattern = Regex.Escape(from.TrimEnd('\\').Replace(@"\", @"\\")) + @"(?=\\\\|"")";
                    var value = to.TrimEnd('\\').Replace(@"\", @"\\").Replace("$", "$$");
                    text = Regex.Replace(text, pattern, value, RegexOptions.IgnoreCase);
                }
                File.WriteAllText(temp, text, ArchiveFile.Utf8);
            }
            // archives made before this field existed have none: the file then keeps the time of the restore
            if (part.MtimeUtcTicks > 0 && part.MtimeUtcTicks <= DateTime.MaxValue.Ticks) File.SetLastWriteTimeUtc(temp, new DateTime(part.MtimeUtcTicks, DateTimeKind.Utc));
            if (File.Exists(destination))
            {
                if (ArchiveFile.Sha256(destination) == ArchiveFile.Sha256(temp)) return false;
                File.Move(destination, $"{destination}.bak-{machine.Now.LocalDateTime:yyyyMMddHHmmssfff}");
            }
            File.Move(temp, destination);
            return true;
        }
        finally { File.Delete(temp); }
    }
}
