using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// The title of an Antigravity chat, for the Chats list and the Storage inventory alike. The summaries row of a subagent, of
/// an unused chat and every chat of an app without a summaries database has none, so it is looked for beside the chat; the id
/// is never shown.
/// </summary>
public static class AgyTitles
{
    private const int MaxLength = 80, MaxLines = 50;

    /// <param name="parent">parent_conversation_id: set for a subagent.</param>
    public static string Of(string dataDir, string id, string? title, string? preview, string? parent, string? agentName) =>
        Given(title) ?? Given(preview) ?? Subagent(dataDir, id, parent, agentName) ?? BrainTitle(dataDir, id) ?? FirstRequest(dataDir, id)
        ?? "Untitled chat";

    /// <summary>
    /// The select list for conversation_summaries: a column this version of the table does not have reads as null.
    /// </summary>
    internal static string Columns(SqliteReader reader, params string[] wanted)
    {
        var have = reader.Query("select name from pragma_table_info('conversation_summaries')")
            .Select(r => r["name"]?.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return string.Join(", ", wanted.Select(column => have.Count == 0 || have.Contains(column) ? column : "null as " + column));
    }

    private static string? Given(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    // what the parent called it when it started it
    private static string? Subagent(string dataDir, string id, string? parent, string? agentName)
    {
        if (string.IsNullOrEmpty(parent)) return null;
        var file = Path.Combine(dataDir, "brain", parent, ".system_generated", "subagents", id + ".json");
        string? role = null, type = null;
        try
        {
            if (File.Exists(file))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("subagentDescriptor", out var descriptor) && descriptor.ValueKind == JsonValueKind.Object)
                    (role, type) = (Text(descriptor, "role"), Text(descriptor, "typeName"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        if (Given(role) is { } named) return Short(named);
        return (Given(agentName) ?? Given(type)) is { } kind ? "Subagent: " + kind : null;
    }

    // the first line of the first top-level brain\<id>\*.md, without heading marks
    private static string? BrainTitle(string dataDir, string id)
    {
        try
        {
            var folder = new DirectoryInfo(Path.Combine(dataDir, "brain", id));
            if (!folder.Exists) return null;
            foreach (var file in folder.EnumerateFiles("*.md").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                var line = File.ReadLines(file.FullName, Encoding.UTF8).Take(12).FirstOrDefault(l => l.Trim().Length > 0);
                if (line is not null) return Given(Regex.Replace(line, @"^\s*#+\s*", "").Trim());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    // the first thing the user asked, from the start of the transcript only: the file can be large
    private static string? FirstRequest(string dataDir, string id)
    {
        var path = Path.Combine(dataDir, "brain", id, ".system_generated", "logs", "transcript.jsonl");
        try
        {
            if (!File.Exists(path)) return null;
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
            for (var n = 0; n < MaxLines && reader.ReadLine() is { } line; n++)
            {
                try
                {
                    using var document = JsonDocument.Parse(line);
                    var step = document.RootElement;
                    if (step.ValueKind != JsonValueKind.Object || Text(step, "type") != "USER_INPUT") continue;
                    var first = AgyTranscript.UserText(Text(step, "content") ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
                    if (first is not null) return Short(first);
                }
                catch (JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static string Short(string text)
    {
        if (text.Length <= MaxLength) return text;
        var keep = MaxLength - 1;
        if (char.IsHighSurrogate(text[keep - 1])) keep--;
        return text[..keep] + "…";
    }

    private static string? Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
