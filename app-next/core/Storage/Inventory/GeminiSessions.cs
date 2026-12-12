using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>What one chat file of Gemini CLI says about itself, as it is kept in the scan cache. Times in milliseconds.</summary>
public sealed record GeminiChatMeta(string? Id = null, string? Title = null, long? Last = null, long? First = null);

/// <summary>
/// Gemini CLI: one session per chat of ~\.gemini\tmp\&lt;project&gt;\chats (with its subagent folder), and one per project for
/// its logs.json and checkpoints. Only chats\, logs.json and .project_root are looked at; only chat files and .project_root
/// are opened. Links are never followed.
/// </summary>
public static partial class StorageInventory
{
    private const string GeminiLogs = ".logs";

    /// <param name="only">The project folder names to build, or null for every one.</param>
    private static List<StorageSession> Gemini(string tmp, Scan scan, IReadOnlySet<string>? only = null)
    {
        var sessions = new List<StorageSession>();
        if (tmp.Length == 0 || !Directory.Exists(tmp)) return sessions;
        if (IsLinked(tmp) || Path.GetDirectoryName(tmp) is { } home && IsLinked(home))
        {
            scan.Warnings.Add($"Gemini CLI chats were not read: {tmp} is reached through a junction or link.");
            return sessions;
        }
        // Entries leaves links out, so nothing is read through one
        var projects = DirMeasure.Entries(tmp).OfType<DirectoryInfo>()
            .Where(d => !Same.Equals(d.Name, "bin") && (only is null || only.Contains(d.Name))).ToList();
        scan.Expect("gemini", projects.Count);
        foreach (var project in projects)
        {
            if (scan.Ct.IsCancellationRequested) break;
            var entries = DirMeasure.Entries(project.FullName);
            var root = ProjectRoot(entries);
            if (entries.OfType<DirectoryInfo>().FirstOrDefault(d => Same.Equals(d.Name, "chats")) is { } chats)
                sessions.AddRange(GeminiChats(chats, project.Name, root, scan));

            var logs = new Builder("gemini", project.Name + GeminiLogs) { Cwd = root, Source = "CLI" };
            logs.Parts.AddRange(entries.OfType<FileInfo>().Where(f => IsGeminiLog(f.Name))
                .Select(f => new StoragePart("gemini-log", f.FullName, "file", f.Length, f.LastWriteTimeUtc.Ticks)));
            if (logs.Parts.Count > 0)
            {
                logs.AltTitle = "Gemini CLI log · " + (root ?? project.Name);
                logs.ActivityFromParts();
                sessions.Add(logs.Build());
            }
            scan.Step("gemini");
        }
        return sessions;
    }

    private static List<StorageSession> GeminiChats(DirectoryInfo chats, string project, string? root, Scan scan)
    {
        var entries = DirMeasure.Entries(chats.FullName);
        var by = new Dictionary<string, Builder>(Same);
        foreach (var file in entries.OfType<FileInfo>().Where(f => IsGeminiChat(f.Name)).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var meta = new GeminiChatMeta();
            if (!DirMeasure.IsCloudPlaceholder(file.Attributes))
                try { meta = scan.Cache.Get(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, GeminiMeta); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    scan.Warnings.Add($"Could not read {file.FullName}: {ex.Message}");
                }
            var id = meta.Id ?? Path.GetFileNameWithoutExtension(file.Name);
            // a .json chat that was resumed lives on as .jsonl under the same id: one chat
            if (!by.TryGetValue(id, out var b)) by[id] = b = new Builder("gemini", id, project) { Cwd = root, Source = "CLI" };
            b.Parts.Add(new StoragePart("gemini-chat", file.FullName, "file", file.Length, file.LastWriteTimeUtc.Ticks));
            b.AltTitle ??= meta.Title;
            if (meta.Last > b.Activity) b.Activity = meta.Last.Value;
            b.Created ??= meta.First;
        }
        foreach (var folder in entries.OfType<DirectoryInfo>())
        {
            if (!by.TryGetValue(folder.Name, out var b)) continue;
            var size = DirMeasure.Measure(folder.FullName, scan.Ct);
            b.Parts.Add(new StoragePart("gemini-subagents", folder.FullName, "dir", size.Bytes, size.NewestTicks, Files: size.Files));
        }
        return by.Values.Select(b =>
        {
            b.ActivityFromParts();
            return b.Build();
        }).ToList();
    }

    private static bool IsGeminiChat(string name) => name.StartsWith("session-", StringComparison.OrdinalIgnoreCase) &&
        (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase));

    private static bool IsGeminiLog(string name) =>
        Same.Equals(name, "logs.json") || name.StartsWith("checkpoint-", StringComparison.OrdinalIgnoreCase);

    private static bool IsLinked(string path) => new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static string? ProjectRoot(IReadOnlyList<FileSystemInfo> entries)
    {
        if (entries.OfType<FileInfo>().FirstOrDefault(f => Same.Equals(f.Name, ".project_root")) is not { Length: > 0 and < 4096 } file) return null;
        try { return File.ReadAllText(file.FullName).Trim() is { Length: > 0 } root ? root : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The project folder a part of a Gemini session lies in: its own folder, or the one above chats.</summary>
    internal static string GeminiProject(StoragePart part)
    {
        var folder = Path.GetDirectoryName(part.Path) ?? "";
        if (part.Role != "gemini-log") folder = Path.GetDirectoryName(folder) ?? "";
        return folder;
    }

    /// <summary>Is every part where a scan would have found it under <paramref name="tmp"/>?</summary>
    internal static bool GeminiShape(StorageSession session, string tmp) => tmp.Length > 0 && session.Parts.All(p =>
    {
        var project = GeminiProject(p);
        return Same.Equals(Path.GetDirectoryName(project), tmp.TrimEnd('\\')) && !Same.Equals(Path.GetFileName(project), "bin") &&
               (p.Role == "gemini-log" ? IsGeminiLog(Path.GetFileName(p.Path))
                   : Same.Equals(Path.GetFileName(Path.GetDirectoryName(p.Path)), "chats"));
    });

    private static bool GeminiForbidden(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower is "credentials.json" or "auth.json" or ".credentials.json" or "oauth_creds.json" or "google_accounts.json"
                   or "installation_id" or "session_index.jsonl" or "history.jsonl" or "conversation_summaries.db"
               || lower.StartsWith("settings.json", StringComparison.Ordinal) || lower.Contains(".sqlite")
               || lower.EndsWith("-wal", StringComparison.Ordinal) || lower.EndsWith("-shm", StringComparison.Ordinal);
    }

    /// <summary>
    /// Looked at again before a Gemini session is touched: a link, a file that must never be touched or a file held open
    /// anywhere in it refuses the whole session. "" when nothing does.
    /// </summary>
    internal static string GeminiRefusal(StorageSession session, Func<string, bool> locked)
    {
        var todo = new Stack<FileSystemInfo>(session.Parts.Select(p =>
            p.Kind == "dir" ? (FileSystemInfo)new DirectoryInfo(p.Path) : new FileInfo(p.Path)));
        try
        {
            while (todo.TryPop(out var entry))
            {
                if (!entry.Exists) continue;
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) return $"{entry.FullName} is a junction or link.";
                if (GeminiForbidden(entry.Name)) return $"{entry.FullName} is a file that is never touched.";
                if (entry is DirectoryInfo folder)
                    foreach (var child in folder.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                        todo.Push(child);
                else if (locked(entry.FullName)) return "A file of this session is open in another program.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"This session could not be checked: {ex.Message}"; }
        return "";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // the id, the first thing the user asked and the times; a line or field that is not understood is passed over
    private static GeminiChatMeta GeminiMeta(string path)
    {
        var meta = new GeminiChatMeta();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        if (!path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var document = JsonDocument.Parse(reader.ReadToEnd());
                meta = GeminiRecord(meta, document.RootElement);
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("messages", out var messages) &&
                    messages.ValueKind == JsonValueKind.Array)
                    foreach (var message in messages.EnumerateArray()) meta = GeminiRecord(meta, message);
            }
            catch (JsonException) { }
            return meta;
        }
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                var record = document.RootElement;
                // updates of the metadata come as {"$set": {...}}
                if (record.ValueKind == JsonValueKind.Object && record.TryGetProperty("$set", out var set)) record = set;
                meta = GeminiRecord(meta, record);
            }
            catch (JsonException) { }
        }
        return meta;
    }

    private static GeminiChatMeta GeminiRecord(GeminiChatMeta meta, JsonElement record)
    {
        if (record.ValueKind != JsonValueKind.Object) return meta;
        string? Text(string name) => record.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (Text("sessionId") is { Length: > 0 } id) meta = meta with { Id = meta.Id ?? id };
        if (StorageMetaReader.Milliseconds(Text("lastUpdated")) is { } last && last > (meta.Last ?? 0)) meta = meta with { Last = last };
        if (StorageMetaReader.Milliseconds(Text("startTime")) is { } first) meta = meta with { First = meta.First ?? first };
        if (meta.Title is null && Text("type") == "user" && record.TryGetProperty("content", out var content))
        {
            var words = Spaces().Replace(GeminiText(content), " ").Trim();
            if (words.Length > 0) meta = meta with { Title = words.Length > 80 ? words[..80] : words };
        }
        return meta;
    }

    private static string GeminiText(JsonElement content) => content.ValueKind switch
    {
        JsonValueKind.String => content.GetString() ?? "",
        JsonValueKind.Array => string.Join(' ', content.EnumerateArray().Select(GeminiText).Where(t => t.Length > 0)),
        JsonValueKind.Object => content.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() ?? "" : "",
        _ => "",
    };
}
