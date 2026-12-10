using System.Collections.Concurrent;
using System.Text.Json;

namespace Switcher.Core;

public sealed record ChatInfo(string Id, string Title, string Folder, double Activity, string? Parent, string? SpawnedFrom, string Account, string Org);

/// <summary>
/// Claude Code chat records: root\account\org\local_*.json, the rules of Get-CodeSessions (ClaudeSwitcher.ps1). A record is large
/// (mostly nested MCP configuration), so only its top-level scalars and spawnedFrom.sessionId are read; the rest is skipped.
/// Read only, and shares the file with Claude Desktop, which keeps records open for writing.
/// </summary>
public static class ChatReader
{
    private static readonly string[] TitleKeys = ["title", "name", "summary", "customTitle", "displayName"];
    private static readonly string[] FolderKeys = ["cwd", "workingDirectory", "projectPath", "folder", "path"];
    private static readonly ConcurrentDictionary<string, (long Length, long Ticks, ChatInfo Chat)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Forgets the records read so far (hot reload, tests).</summary>
    public static void Reset() => Cache.Clear();

    public static List<ChatInfo> Read(string root, Action<int, int>? progress = null)
    {
        var files = new List<(FileInfo File, string Account, string Org)>();
        foreach (var account in Directories(root))
            foreach (var org in Directories(account.FullName))
            {
                // broken junctions left by Claude's data move must not abort the list
                try { foreach (var f in org.GetFiles("local_*.json")) files.Add((f, account.Name, org.Name)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

        var read = new ConcurrentBag<(ChatInfo Chat, long Ticks)>();
        var done = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 8 }, entry =>
        {
            var chat = ReadOne(entry.File, entry.Account, entry.Org);
            if (chat is not null) read.Add((chat, entry.File.LastWriteTimeUtc.Ticks));
            var n = Interlocked.Increment(ref done);
            if (n % 50 == 0 || n == files.Count) progress?.Invoke(n, files.Count);
        });

        // the same chat can sit under two accounts after a copy: list it once, from the file written last
        return read.GroupBy(r => r.Chat.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(r => r.Ticks).First().Chat)
            .OrderByDescending(c => c.Activity)
            .ToList();
    }

    private static DirectoryInfo[] Directories(string path)
    {
        try { return new DirectoryInfo(path).GetDirectories(); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static ChatInfo? ReadOne(FileInfo file, string account, string org)
    {
        try
        {
            long length = file.Length, ticks = file.LastWriteTimeUtc.Ticks;
            if (Cache.TryGetValue(file.FullName, out var hit) && hit.Length == length && hit.Ticks == ticks) return hit.Chat;
            var chat = Parse(Path.GetFileNameWithoutExtension(file.Name), ReadShared(file.FullName), file.LastWriteTimeUtc, account, org);
            Cache[file.FullName] = (length, ticks, chat);
            return chat;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>A record that is not a JSON object (half written, damaged) still lists, with a placeholder title.</summary>
    public static ChatInfo Parse(string id, byte[] bytes, DateTime writtenUtc, string account, string org)
    {
        var text = new Dictionary<string, string>(StringComparer.Ordinal);
        double? activity = null;
        string? spawnedFrom = null;
        try
        {
            var span = bytes.AsSpan();
            if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
            var reader = new Utf8JsonReader(span);
            if (reader.Read() && reader.TokenType == JsonTokenType.StartObject)
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    var name = reader.GetString()!;
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.String) text[name] = reader.GetString()!;
                    else if (reader.TokenType == JsonTokenType.Number && name == "lastActivityAt") activity = reader.GetDouble();
                    else if (name == "spawnedFrom" && reader.TokenType == JsonTokenType.StartObject)
                    {
                        var inner = reader;
                        using var doc = JsonDocument.ParseValue(ref inner);
                        if (doc.RootElement.TryGetProperty("sessionId", out var s) && s.ValueKind == JsonValueKind.String) spawnedFrom = s.GetString();
                        reader = inner;
                    }
                    else reader.Skip();
                }
        }
        catch (JsonException) { }

        string? First(string[] keys) => keys.Select(k => text.GetValueOrDefault(k)?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));

        var folder = First(FolderKeys);
        var leaf = folder is null ? "" : folder.Contains("\\scratch-workspaces\\") ? "(no folder)" : Path.GetFileName(folder.TrimEnd('\\', '/'));
        var shortId = id.Length > 6 ? id.Substring(6, Math.Min(8, id.Length - 6)) : id;
        return new ChatInfo(id, First(TitleKeys) ?? $"Chat {shortId}", leaf,
            activity ?? new DateTimeOffset(writtenUtc, TimeSpan.Zero).ToUnixTimeMilliseconds(),
            First(["forkedFromSessionId"]), spawnedFrom, account, org);
    }
}
