using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>CreatedAt is Unix milliseconds. TitleFound is false when Title is only the placeholder.</summary>
public sealed record TranscriptFacts(string Id, string? Cwd, long? CreatedAt, string Title, bool TitleFound);

/// <summary>What a Claude Code transcript says about its chat (Get-ClaudeTranscriptFacts).</summary>
public static class Transcript
{
    /// <summary>The first sentence of a text, at most 80 characters, without its closing full stop.</summary>
    public static string Sentence(string? text, int max = 80)
    {
        var line = (text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.Trim().Length > 0);
        if (line is null) return "";
        var t = Regex.Replace(line, @"\s+", " ").Trim();
        var m = Regex.Match(t, @"^(.+?[.!?])(\s|$)");
        if (m.Success) t = m.Groups[1].Value.TrimEnd('.', '!', '?');
        return t.Length > max ? t[..max].TrimEnd() : t;
    }

    /// <summary>Lines are parsed only while something is still missing, plus the title lines. Shares the file with its writer.</summary>
    public static TranscriptFacts Facts(string path)
    {
        var id = Path.GetFileNameWithoutExtension(path);
        string? cwd = null, custom = null, ai = null;
        long? created = null;
        var first = "";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            var isTitle = line.Contains("\"custom-title\"", StringComparison.Ordinal) || line.Contains("\"ai-title\"", StringComparison.Ordinal);
            if (!isTitle && cwd is not null && created is not null && first.Length > 0) continue;
            if (!line.StartsWith('{')) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var o = doc.RootElement;
                var type = Text(o, "type")?.ToLowerInvariant();
                if (type == "custom-title" && Text(o, "customTitle") is { Length: > 0 } c) custom = c;
                else if (type == "ai-title" && Text(o, "aiTitle") is { Length: > 0 } a) ai = a;
                if (cwd is null && Text(o, "cwd") is { Length: > 0 } folder) cwd = folder;
                if (created is null && Text(o, "timestamp") is { } stamp &&
                    DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) created = at.ToUnixTimeMilliseconds();
                if (first.Length == 0 && type == "user" && !True(o, "isSidechain") && !True(o, "isMeta")) first = Sentence(UserText(o));
            }
        }
        var found = custom ?? ai ?? (first.Length > 0 ? first : null);
        return new TranscriptFacts(id, cwd, created, found ?? "Recovered chat " + id[..Math.Min(8, id.Length)], found is not null);
    }

    private static string? Text(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool True(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    // a user message is a string, or a list whose first text block counts
    private static string UserText(JsonElement o)
    {
        if (!o.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("content", out var content)) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString()!;
        if (content.ValueKind != JsonValueKind.Array) return "";
        foreach (var block in content.EnumerateArray())
            if (Text(block, "type") == "text" && Text(block, "text") is { Length: > 0 } text) return text;
        return "";
    }
}
