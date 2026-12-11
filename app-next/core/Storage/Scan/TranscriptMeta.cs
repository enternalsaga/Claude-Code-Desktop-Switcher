using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>Of a Claude transcript: First and Last are Unix milliseconds.</summary>
public sealed record StorageTranscriptMeta(string? Title = null, string? Cwd = null, long? First = null, long? Last = null);

/// <summary>
/// Of the desktop app's local_&lt;id&gt;.json: which transcript it lists, and its title, folder and times. Prior: the
/// transcripts it listed before each resume; required, so that a cache entry written without it is read again.
/// </summary>
public sealed record StorageLocalMeta(string? Cli = null, string? Title = null, string? Cwd = null, long? Activity = null, long? Created = null,
    [property: JsonRequired] IReadOnlyList<string>? Prior = null);

/// <summary>
/// Reads the head and the tail of a jsonl, never the middle (Read-JsonlHeadTail, Read-StorageClaudeJsonlMeta and
/// Read-StorageLocalMeta). Only title lines and the first user message are parsed as JSON.
/// </summary>
public static class StorageMetaReader
{
    private const int Window = 65536, MaxWindow = 1024 * 1024, HeadLines = 80, MaxLine = 300_000, MaxUserLine = 20_000;
    private static readonly Regex Cwd = new("\"cwd\":\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Stamp = new("\"timestamp\":\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Title = new("^\\{\"type\":\"(custom-title|ai-title|summary)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Unix milliseconds, a time without a zone taken as UTC.</summary>
    public static long? Milliseconds(string? text) => DateTimeOffset.TryParse(text?.Trim(), CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal, out var at) ? at.ToUnixTimeMilliseconds() : null;

    /// <summary>
    /// A line longer than the window is cut at its edge and dropped, so a folder or a time can be missing: read again with a
    /// window twice as big, up to 1 MB.
    /// </summary>
    public static StorageTranscriptMeta Transcript(string path)
    {
        if (DirMeasure.IsCloudPlaceholder(File.GetAttributes(path))) return new StorageTranscriptMeta();
        for (var window = Window; ; window *= 2)
        {
            var (head, tail, complete) = HeadTail(path, window);
            var meta = Parse(head, tail);
            if (meta is { Cwd: not null, First: not null, Last: not null } || complete || window >= MaxWindow) return meta;
        }
    }

    /// <summary>The first and last <paramref name="window"/> bytes as whole lines; a file that fits in both is read once.</summary>
    public static (string[] Head, string[] Tail, bool Complete) HeadTail(string path, int window = Window)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var size = stream.Length;
        if (size <= 2L * window)
        {
            var all = Lines(stream, 0, (int)size);
            return (all, all, true);
        }
        var head = Lines(stream, 0, window);
        var tail = Lines(stream, size - window, window);
        return (head.SkipLast(1).ToArray(), tail.Skip(1).ToArray(), false);
    }

    private static string[] Lines(Stream stream, long offset, int count)
    {
        var buffer = new byte[count];
        stream.Seek(offset, SeekOrigin.Begin);
        var got = stream.ReadAtLeast(buffer, count, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buffer, 0, got).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToArray();
    }

    private static StorageTranscriptMeta Parse(string[] head, string[] tail)
    {
        string? cwd = null, user = null;
        long? first = null, last = null;
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in head.Take(HeadLines).Where(l => l.Length <= MaxLine))
        {
            if (cwd is null && Cwd.Match(line) is { Success: true } c) cwd = Unescape(c.Groups[1].Value);
            if (first is null && Stamp.Match(line) is { Success: true } t) first = Milliseconds(t.Groups[1].Value);
            if (TitleOf(line) is var (kind, text)) titles.TryAdd(kind, text);
            if (user is null && line.Length < MaxUserLine && line.Contains("\"type\":\"user\"", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("\"isMeta\":true", StringComparison.OrdinalIgnoreCase))
                user = UserText(line);
        }
        // a rename is appended at the end: walking back, the first one seen is the newest and the tail beats the head
        var inTail = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = tail.Length - 1; i >= 0; i--)
        {
            var line = tail[i];
            if (line.Length > MaxLine) continue;
            if (last is null && Stamp.Match(line) is { Success: true } t) last = Milliseconds(t.Groups[1].Value);
            if (TitleOf(line) is var (kind, text) && inTail.Add(kind)) titles[kind] = text;
        }
        var title = titles.GetValueOrDefault("custom-title") ?? titles.GetValueOrDefault("ai-title") ?? titles.GetValueOrDefault("summary") ?? user;
        return new StorageTranscriptMeta(title, string.IsNullOrEmpty(cwd) ? null : cwd, first, last);
    }

    private static string Unescape(string value)
    {
        try { return Regex.Unescape(value); }
        catch (ArgumentException) { return value; }
    }

    private static (string Kind, string Text)? TitleOf(string line)
    {
        if (Title.Match(line) is not { Success: true } match) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            return FirstString(doc.RootElement, "customTitle", "aiTitle", "title", "summary") is { } text ? (match.Groups[1].Value, text) : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? UserText(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (Of(doc.RootElement, "message") is not { } message || Of(message, "content") is not { } content) return null;
            string? text = null;
            if (content.ValueKind == JsonValueKind.String) text = content.GetString();
            else if (content.ValueKind == JsonValueKind.Array)
                foreach (var block in content.EnumerateArray())
                    if (Of(block, "type")?.ToString() == "text")
                    {
                        text = Of(block, "text")?.ToString();
                        break;
                    }
            if (string.IsNullOrEmpty(text) || text.TrimStart().StartsWith('<')) return null;
            var one = Regex.Replace(text, @"\s+", " ").Trim();
            return one.Length > 80 ? one[..80] : one.Length > 0 ? one : null;
        }
        catch (JsonException) { return null; }
    }

    private static JsonElement? Of(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) ? v : null;

    private static string? FirstString(JsonElement o, params string[] names)
    {
        foreach (var name in names)
            if (Of(o, name) is { ValueKind: JsonValueKind.String } v && v.GetString()!.Trim() is { Length: > 0 } text) return text;
        return null;
    }

    /// <summary>
    /// Throws when the file cannot be opened or is not a JSON object (the app may be writing it right now): an empty answer
    /// would be kept and would make the session look CLI-only.
    /// </summary>
    public static StorageLocalMeta Local(string path)
    {
        string text;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8)) text = reader.ReadToEnd();
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("the file is not a JSON object");
        var keys = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in doc.RootElement.EnumerateObject())
            if (!keys.TryAdd(property.Name, property.Value)) throw new JsonException($"duplicated key '{property.Name}'");

        string? First(params string[] names)
        {
            foreach (var name in names)
                if (keys.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim() is { Length: > 0 } s) return s;
            return null;
        }
        long? Number(string name) => keys.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Number ? (long)Math.Round(v.GetDouble()) : null;
        var prior = keys.TryGetValue("priorCliSessionIds", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!.Trim()).Where(s => s.Length > 0).ToArray()
            : [];
        return new StorageLocalMeta(First("cliSessionId"), First("title", "name", "summary", "customTitle", "displayName"),
            First("cwd", "originCwd", "workingDirectory"), Number("lastActivityAt"), Number("createdAt"), prior);
    }
}
