using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>Status: copied, updated, exists, kind-mismatch, no-native, close-first (its app is open) or failed with a Reason.</summary>
public sealed record AgyImportResult(string Status, string Reason = "");

/// <summary>A chat into a bundle, a bundle into an app, and the handoff into Antigravity (Harness.Antigravity.Chats.ps1).</summary>
public static class AgyTransfer
{
    public const long MaxDatabaseBytes = 50L << 20;
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // everything under brain\<id> except browser_recordings; links are not followed
    private static List<BundleInput> BrainFiles(string dataDir, string id)
    {
        var folder = new DirectoryInfo(Path.Combine(dataDir, "brain", id));
        var files = new List<BundleInput>();
        if (!folder.Exists) return files;
        var pending = new Stack<DirectoryInfo>([folder]);
        while (pending.TryPop(out var current))
            foreach (var item in current.EnumerateFileSystemInfos())
            {
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (item is DirectoryInfo sub)
                {
                    if (!sub.Name.Equals("browser_recordings", StringComparison.OrdinalIgnoreCase)) pending.Push(sub);
                }
                else files.Add(new("native", $"native/brain/{id}/{Path.GetRelativePath(folder.FullName, item.FullName).Replace('\\', '/')}", item.FullName));
            }
        return files;
    }

    private static long StepCount(string database)
    {
        using var reader = new SqliteReader(database);
        return Convert.ToInt64(reader.Query("select count(*) as n from steps")[0]["n"]);
    }

    /// <summary>
    /// An old .pb chat has only its brain files and no transcript. A database over the limit is refused unless
    /// <paramref name="allowLarge"/>: nothing is cut down silently.
    /// </summary>
    public static BundleManifest Export(AgyChat chat, string outPath, ExportOptions options, bool allowLarge = false, long maxDatabaseBytes = MaxDatabaseBytes)
    {
        var (id, dataDir) = (chat.ChatId, chat.Profile.DataDir);
        var files = BrainFiles(dataDir, id);
        var entries = new List<TranscriptEntry>();
        long? steps = null;
        var from = "none";
        string? snapshot = null;
        try
        {
            if (chat.Format == "db")
            {
                var database = Path.Combine(dataDir, "conversations", id + ".db");
                var size = new FileInfo(database).Length;
                if (size > maxDatabaseBytes && !allowLarge)
                    throw new BundleException($"Conversation database is {size / (double)(1 << 20):N1} MB, over the {maxDatabaseBytes >> 20} MB limit. Export it again with the large-file option.");
                snapshot = SqliteReader.Snapshot(database);
                // the app's transcript.jsonl when there is one, else the database: entries and step count from the same source
                var jsonl = files.FirstOrDefault(f => f.Path.Equals($"native/brain/{id}/.system_generated/logs/transcript.jsonl", StringComparison.OrdinalIgnoreCase));
                if (jsonl is not null)
                {
                    var read = AgyTranscript.Read(jsonl.SourcePath!);
                    (entries, steps, from) = (read.Entries, read.Steps, "jsonl");
                }
                else (entries, steps, from) = (AgyProto.Entries(snapshot), StepCount(snapshot), "db");
                files.Add(new("native", $"native/conversations/{id}.db", snapshot));
                if (File.Exists(snapshot + "-wal")) files.Add(new("native", $"native/conversations/{id}.db-wal", snapshot + "-wal"));
            }
            var redacted = HandoffMarkdown.Protect(entries);
            var findings = files.Where(f => Regex.IsMatch(f.SourcePath!, @"\.(jsonl?|txt|md|log)$", RegexOptions.IgnoreCase))
                .Sum(f => SecretScan.Scan(File.ReadAllText(f.SourcePath!)).Count);
            var artifacts = files.Where(f => Regex.IsMatch(f.Path, $@"^native/brain/{Regex.Escape(id)}/[^/]+\.md$")).Select(f => f.Path.Split('/')[^1]).ToList();
            var markdown = HandoffMarkdown.Create(
                redacted.Count > 0 ? redacted : [new("user", "(No transcript is available for this conversation; see the listed artifacts.)")],
                "antigravity", chat.Title, chat.Cwd, artifacts: artifacts);
            var at = chat.Cwd is null ? new CwdRef(null, null, null) : CwdRefs.From(chat.Cwd, options.PathRoots);
            var source = new JsonObject
            {
                ["harness"] = "antigravity", ["harnessVersion"] = options.HarnessVersion, ["profileLabel"] = options.ProfileLabel,
                ["machineId"] = options.MachineId, ["machineName"] = options.MachineName, ["chatId"] = id, ["parentChatId"] = chat.Parent,
                ["title"] = chat.Title, ["cwd"] = new JsonObject { ["absolute"] = at.Absolute, ["root"] = at.Root, ["relative"] = at.Relative },
                ["createdAt"] = null, ["lastActivityAt"] = chat.Activity,
                ["antigravity"] = new JsonObject { ["kind"] = chat.Profile.Kind, ["format"] = chat.Format, ["stepCount"] = steps, ["transcriptSource"] = from },
            };
            // the trailing newline also keeps the file from being empty
            var lines = string.Join("\n", redacted.Select(e => ClaudeExport.Json(e).ToJsonString(Compact))) + "\n";
            return HarnessBundle.Create(outPath, source,
                [.. files, new BundleInput("transcript", "transcript.md", Content: markdown), new BundleInput("transcript", "transcript.jsonl", Content: lines)],
                new BundleRedaction(true, findings, true), options.PreviousBundleId);
        }
        finally
        {
            if (snapshot is not null) SqliteReader.Remove(snapshot);
        }
    }

    // newest write to the database or its -wal: the app writes new steps to the -wal first
    private static long Written(string database) => new[] { database, database + "-wal" }.Where(File.Exists)
        .Max(f => new DateTimeOffset(File.GetLastWriteTimeUtc(f)).ToUnixTimeMilliseconds());

    // the old files go back where the app looks for them; one that cannot stays as its .bak
    private static void PutBack(List<(string From, string To)> moved)
    {
        foreach (var (from, to) in moved)
            try { File.Move(to, from, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Puts a bundle's conversation into the app's data folder. The app must be closed, as it rewrites its own files;
    /// conversation_summaries.db is left alone because the app restores the conversation by itself when it starts.
    /// </summary>
    public static AgyImportResult Import(string bundlePath, AgyProfile profile, SafeWriter writer, ProfileGuard guard, CancellationToken cancel = default)
    {
        var work = Path.Combine(Path.GetTempPath(), $"agy-import-{Guid.NewGuid():N}");
        try
        {
            var manifest = HarnessBundle.Read(bundlePath, work, ct: cancel);
            var source = manifest.Source;
            if (source["harness"]?.ToString() != "antigravity") return new("failed", $"Not an Antigravity bundle: {source["harness"]}");
            // the CLI keeps its chats in the same form as both apps; the app and the IDE do not go into each other
            var kind = source["antigravity"]?["kind"]?.ToString();
            var fits = kind == profile.Kind || kind == "cli" && profile.Kind is "app" or "ide" || profile.Kind == "cli" && kind is "app" or "ide";
            if (!fits) return new("kind-mismatch");
            var id = source["chatId"]?.ToString() ?? "";
            // a bundle may come from another machine: its chat id builds the paths that are written to
            if (!Regex.IsMatch(id, CodexImport.Uuid)) return new("failed", "Invalid conversation id in bundle");
            var name = $"native/conversations/{id}.db";
            if (!manifest.Files.Any(f => f.Path.Equals(name, StringComparison.OrdinalIgnoreCase))) return new("no-native");
            if (!guard.TestAntigravity(profile).Idle) return new("close-first", $"Close {profile.Name} first");
            var target = Path.Combine(profile.DataDir, "conversations", id + ".db");
            // only a chat that is there can be open in agy; a new one is written while it runs
            if (profile.Kind == "cli" && File.Exists(target) && new[] { target, target + "-wal", target + "-shm",
                    Path.Combine(profile.DataDir, "presence", id + ".lock") }.Any(StorageGuard.IsLocked))
                return new("close-first", "Close this conversation in agy first");
            var status = "copied";
            if (File.Exists(target))
            {
                if (!(long.TryParse(source["lastActivityAt"]?.ToString(), out var activity) && activity > Written(target))) return new("exists");
                status = "updated";
            }
            var brain = new DirectoryInfo(Path.Combine(work, "native", "brain", id));
            // file by file: files only this side has (browser_recordings, newer notes) stay
            var notes = !brain.Exists ? [] : brain
                .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
                .Select(f => (From: f.FullName, To: Path.Combine(profile.DataDir, "brain", id, Path.GetRelativePath(brain.FullName, f.FullName))))
                .ToList();
            // an isolated profile: every target is checked before anything is moved or written
            foreach (var path in new[] { target, target + "-wal", target + "-shm", Path.Combine(profile.DataDir, "brain", id) }
                         .Concat(notes.Select(n => n.To)))
                AgyPaths.CheckIsolated(path);
            var moved = new List<(string From, string To)>();
            try
            {
                // what is replaced is kept beside it
                var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
                if (status == "updated")
                    foreach (var suffix in new[] { "", "-wal", "-shm" })
                        if (File.Exists(target + suffix))
                        {
                            File.Move(target + suffix, $"{target}{suffix}.bak-{stamp}", true);
                            moved.Add((target + suffix, $"{target}{suffix}.bak-{stamp}"));
                        }
                writer.CopyFrom(target, Path.Combine(work, "native", "conversations", id + ".db"), op: "agy-import");
                var wal = Path.Combine(work, "native", "conversations", id + ".db-wal");
                if (File.Exists(wal)) writer.CopyFrom(target + "-wal", wal, op: "agy-import");
            }
            catch
            {
                PutBack(moved);
                throw;
            }
            foreach (var (from, to) in notes) writer.CopyFrom(to, from, op: "agy-import");
            return new(status);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return new("failed", ex.Message); }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The shared handoff; the host copies the prompt and launches the app, as Antigravity has no deep link. The IDE opens a
    /// folder of its own choosing, so its prompt also names the original working folder.
    /// </summary>
    public static HandoffFile Handoff(string bundlePath, AgyProfile profile, string handoffFolder)
    {
        var handoff = HarnessHandoff.Write(bundlePath, handoffFolder, "antigravity");
        if (profile.Kind != "ide") return handoff;
        var cwd = handoff.Manifest.Source["cwd"]?["absolute"]?.ToString() ?? "";
        // the manifest may come from another machine: only an absolute path without control characters is quoted
        return Regex.IsMatch(cwd, @"\A(?:[A-Za-z]:\\|\\\\[^\\])") && !cwd.Any(c => c < 0x20 || c == 0x7F)
            ? handoff with { Prompt = $"{handoff.Prompt} The work was done in the folder {cwd}; open that folder first." } : handoff;
    }
}
