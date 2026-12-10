using System.Text;
using System.Text.Json;
using ZstdSharp;

namespace Switcher.Core;

/// <summary>
/// A rollout file, plain .jsonl or compressed .jsonl.zst, as transcript entries (ConvertFrom-CodexRollout). Reasoning, token
/// counts, turn context and injected system messages are dropped; a tool output joins its call by call_id.
/// </summary>
public static class CodexRollout
{
    private static readonly string[] SystemTags = ["# AGENTS.md instructions", "<INSTRUCTIONS>", "<environment_context",
        "<user_instructions", "<permissions", "<collaboration_mode", "<turn_aborted", "<skill>", "<user_shell_command"];
    private static readonly string[] ArgNames = ["cmd", "command", "path", "query", "url", "pattern", "input"];

    /// <summary>Codex injects project instructions and environment data as "user" messages, each behind a known tag.</summary>
    public static bool IsSystemMessage(string? text) =>
        SystemTags.Any(tag => (text ?? "").TrimStart().StartsWith(tag, StringComparison.OrdinalIgnoreCase));

    /// <summary>The whole text; Codex may be writing the file. A .zst one that is damaged throws InvalidDataException.</summary>
    public static string ReadText(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using Stream stream = path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) ? new DecompressionStream(file) : file;
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (ZstdException ex) { throw new InvalidDataException($"The compressed rollout cannot be read: {ex.Message}", ex); }
    }

    public static List<TranscriptEntry> Entries(string path) => Parse(ReadText(path));

    public static List<TranscriptEntry> Parse(string text)
    {
        var entries = new List<TranscriptEntry>();
        var calls = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (doc) Add(entries, calls, doc.RootElement);
        }
        return entries;
    }

    private static void Add(List<TranscriptEntry> entries, Dictionary<string, int> calls, JsonElement o)
    {
        if (Text(o, "type") != "response_item" || Of(o, "payload") is not { ValueKind: JsonValueKind.Object } p) return;
        var ts = Of(o, "timestamp") is { ValueKind: JsonValueKind.String } stamp ? stamp.GetString() : null;
        var type = Text(p, "type");
        switch (type)
        {
            case "message":
                var role = Text(p, "role");
                if (role is not ("user" or "assistant")) return;
                var said = Of(p, "content") is { ValueKind: JsonValueKind.Array } content
                    ? string.Join("\n", content.EnumerateArray().Select(c => Text(c, "text")).Where(t => t.Length > 0))
                    : "";
                if (said.Length > 0 && !(role == "user" && IsSystemMessage(said))) entries.Add(new(role, said, ts));
                break;
            case "function_call" or "custom_tool_call":
                var arg = type == "function_call" ? ToolArg(Text(p, "arguments")) : Text(p, "input");
                calls[Text(p, "call_id")] = entries.Count;
                entries.Add(new("tool", "", ts, new TranscriptTool(Text(p, "name"), arg, "")));
                break;
            case "function_call_output" or "custom_tool_call_output":
                if (calls.TryGetValue(Text(p, "call_id"), out var at))
                    entries[at] = entries[at] with { Tool = entries[at].Tool! with { Output = Output(Of(p, "output")) } };
                break;
        }
    }

    // the command or path inside a JSON arguments string, else the raw text
    private static string ToolArg(string arguments)
    {
        if (arguments.Length == 0) return "";
        try
        {
            using var doc = JsonDocument.Parse(arguments);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return arguments;
            foreach (var name in ArgNames)
            {
                if (Of(doc.RootElement, name) is not { } value) continue;
                var joined = value.ValueKind == JsonValueKind.Array
                    ? string.Join(" ", value.EnumerateArray().Select(v => v.ToString()))
                    : value.ValueKind is JsonValueKind.Null or JsonValueKind.False ? "" : value.ToString();
                if (joined.Length > 0 && joined != "0") return joined;
            }
        }
        catch (JsonException) { }
        return arguments;
    }

    private static string Output(JsonElement? output) => output switch
    {
        { ValueKind: JsonValueKind.String } s => s.GetString()!,
        { ValueKind: JsonValueKind.Array } a => string.Join("\n", a.EnumerateArray()
            .Where(v => v.ValueKind == JsonValueKind.String || Of(v, "text") is not null)
            .Select(v => v.ValueKind == JsonValueKind.String ? v.GetString()! : Text(v, "text"))),
        { ValueKind: JsonValueKind.Object } o => Text(o, "text"),
        _ => "",
    };

    private static JsonElement? Of(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) ? v : null;

    private static string Text(JsonElement o, string name) => Of(o, name) is { ValueKind: JsonValueKind.String } v ? v.GetString()! : "";
}
