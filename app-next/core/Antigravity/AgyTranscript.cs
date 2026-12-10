using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>Entries, the number of readable lines (one per step) and the lines that were not JSON.</summary>
public sealed record AgyTranscriptRead(List<TranscriptEntry> Entries, int Steps, int Skipped);

/// <summary>brain\&lt;id&gt;\.system_generated\logs\transcript.jsonl, written by the app itself. Thinking is dropped.</summary>
public static class AgyTranscript
{
    private static readonly string[] SystemSteps = ["SYSTEM_MESSAGE", "CHECKPOINT", "CONVERSATION_HISTORY", "ERROR_MESSAGE"];
    private static readonly string[] ArgNames = ["toolSummary", "CommandLine", "command", "TargetFile", "AbsolutePath", "Path", "Query", "Url"];

    /// <summary>The one-line argument of a tool call: its own summary first, then command or path.</summary>
    public static string ToolArg(JsonElement? arguments)
    {
        if (arguments is not { } a) return "";
        if (a.ValueKind != JsonValueKind.Object) return a.ValueKind == JsonValueKind.Null ? "" : a.ToString();
        var texts = a.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.Length > 0).ToList();
        foreach (var name in ArgNames)
            foreach (var p in texts)
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return p.Value.GetString()!;
        return texts.Count > 0 ? texts[0].Value.GetString()! : "";
    }

    public static string ToolArgOfJson(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return ToolArg(document.RootElement);
        }
        catch (JsonException) { return Regex.Replace(json, @"\s+", " ").Trim(); }
    }

    /// <summary>What is inside &lt;USER_REQUEST&gt;, or the content without its metadata block.</summary>
    public static string UserText(string content)
    {
        var request = Regex.Match(content, "<USER_REQUEST>(.*?)</USER_REQUEST>", RegexOptions.Singleline);
        return request.Success ? request.Groups[1].Value.Trim()
            : Regex.Replace(content, "<ADDITIONAL_METADATA>.*?</ADDITIONAL_METADATA>", "", RegexOptions.Singleline).Trim();
    }

    public static AgyTranscriptRead Read(string path)
    {
        var entries = new List<TranscriptEntry>();
        var pending = new Queue<int>();
        var (steps, skipped) = (0, 0);
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonDocument document;
            try { document = JsonDocument.Parse(line); }
            catch (JsonException) { skipped++; continue; }
            using (document)
            {
                var o = document.RootElement;
                if (o.ValueKind != JsonValueKind.Object) continue;
                steps++;
                var type = Text(o, "type");
                if (SystemSteps.Contains(type, StringComparer.OrdinalIgnoreCase)) continue;
                var (content, at) = (Text(o, "content"), Text(o, "created_at") is { Length: > 0 } stamp ? stamp : null);
                if (type == "USER_INPUT")
                {
                    if (UserText(content) is { Length: > 0 } said) entries.Add(new("user", said, at));
                }
                else if (type == "PLANNER_RESPONSE")
                {
                    if (content.Length > 0) entries.Add(new("assistant", content, at));
                    if (!o.TryGetProperty("tool_calls", out var calls) || calls.ValueKind != JsonValueKind.Array) continue;
                    foreach (var call in calls.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object))
                    {
                        pending.Enqueue(entries.Count);
                        var arguments = call.TryGetProperty("args", out var args) ? args : (JsonElement?)null;
                        entries.Add(new("tool", "", at, new TranscriptTool(Text(call, "name"), ToolArg(arguments), "")));
                    }
                }
                // any other step is a tool result: it belongs to the oldest call that has no output yet
                else if (content.Length > 0 && pending.TryDequeue(out var index))
                    entries[index] = entries[index] with { Tool = entries[index].Tool! with { Output = content } };
            }
        }
        return new(entries, steps, skipped);
    }

    private static string Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
}
