using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>The transcript of a session as the trim copy and the summary read it.</summary>
public static class StorageTranscripts
{
    /// <summary>
    /// ConvertFrom-ClaudeJsonl: reasoning, queue and attachment lines are dropped; a tool result is attached to its call.
    /// The Codex and Antigravity readers come with their services (S14, S15).
    /// </summary>
    public static List<TranscriptEntry> Entries(StorageSession session)
    {
        var path = session.Harness == "claude" ? session.Parts.FirstOrDefault(p => p.Role == "transcript")?.Path : null;
        if (path is null) throw new StorageException("transcript-missing: this session has no transcript file to read.");
        var entries = new List<TranscriptEntry>();
        var calls = new Dictionary<string, int>();
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            JsonObject? o;
            try { o = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { continue; }
            if (o is null || Text(o, "type") is not ("user" or "assistant") || o["isMeta"]?.ToString() == "true" || o["message"] is not JsonObject message) continue;
            var (role, ts) = (Text(o, "type"), Text(o, "timestamp"));
            if (message["content"] is JsonValue plain && plain.TryGetValue<string>(out var whole))
            {
                entries.Add(new(role, whole, ts));
                continue;
            }
            var texts = new List<string>();
            var tools = new List<(string Id, TranscriptEntry Entry)>();
            foreach (var part in (message["content"] as JsonArray ?? []).OfType<JsonObject>())
                switch (Text(part, "type"))
                {
                    case "text": texts.Add(Text(part, "text")); break;
                    case "tool_use": tools.Add((Text(part, "id"), new("tool", "", ts, new TranscriptTool(Text(part, "name"), Argument(part["input"] as JsonObject), "")))); break;
                    case "tool_result":
                        var id = Text(part, "tool_use_id");
                        var at = tools.FindIndex(t => t.Id == id);
                        if (at >= 0) tools[at] = (id, WithOutput(tools[at].Entry, ResultText(part["content"])));
                        else if (calls.TryGetValue(id, out var earlier)) entries[earlier] = WithOutput(entries[earlier], ResultText(part["content"]));
                        break;
                }
            if (texts.Count > 0) entries.Add(new(role, string.Join('\n', texts), ts));
            foreach (var (id, entry) in tools)
            {
                calls[id] = entries.Count;
                entries.Add(entry);
            }
        }
        return entries;
    }

    private static TranscriptEntry WithOutput(TranscriptEntry entry, string output) => entry with { Tool = entry.Tool! with { Output = output } };

    private static string Text(JsonObject o, string name) => ArchiveFile.Text(o, name);

    private static string Argument(JsonObject? input)
    {
        if (input is null) return "";
        foreach (var name in new[] { "command", "file_path", "path", "pattern", "url", "query", "description", "prompt" })
            if (Text(input, name) is { Length: > 0 } value) return value;
        return input.Select(p => p.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).FirstOrDefault(s => s is not null) ?? "";
    }

    private static string ResultText(JsonNode? content) => content switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonArray a => string.Join('\n', a.OfType<JsonObject>().Where(p => Text(p, "type") == "text").Select(p => Text(p, "text"))),
        _ => "",
    };
}
