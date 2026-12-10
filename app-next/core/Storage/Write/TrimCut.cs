using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

public sealed record TrimStats(int Items, long BytesBefore, long BytesAfter);

/// <summary>
/// How a file is cut (Storage.Compact.ps1): a tool output over 16 KB keeps its first 2 KB, a marker and its last 1 KB, an
/// image in a tool result becomes [image trimmed], and every other line is copied byte for byte.
/// </summary>
public static class TrimCut
{
    public const int Threshold = 16 * 1024, Head = 2 * 1024, Tail = 1024;

    public static (string Text, bool Cut) Text(string text, string key)
    {
        if (text.Length <= Threshold) return (text, false);
        var marker = $"\n[... {Math.Round((text.Length - Head - Tail) / 1024.0)} KB trimmed; full output in archive {key} ...]\n";
        return (text[..Head] + marker + text[^Tail..], true);
    }

    /// <summary>The tool results of one Claude line; null when nothing was cut.</summary>
    public static (string Line, int Items)? ClaudeLine(string line, string key)
    {
        if (!line.Contains("\"tool_result\"")) return null;
        if (Parse(line) is not { } o || o["message"] is not JsonObject message || message["content"] is not JsonArray content) return null;
        var items = 0;
        foreach (var block in content.OfType<JsonObject>().Where(b => ArchiveFile.Text(b, "type") == "tool_result"))
        {
            if (block["content"] is JsonValue v && v.TryGetValue<string>(out var whole))
            {
                var (cut, did) = Text(whole, key);
                if (did)
                {
                    block["content"] = cut;
                    items++;
                }
            }
            else if (block["content"] is JsonArray parts)
                for (var i = 0; i < parts.Count; i++)
                {
                    if (parts[i] is not JsonObject part) continue;
                    if (ArchiveFile.Text(part, "type") == "image")
                    {
                        parts[i] = new JsonObject { ["type"] = "text", ["text"] = "[image trimmed]" };
                        items++;
                    }
                    else if (ArchiveFile.Text(part, "type") == "text" && Text(ArchiveFile.Text(part, "text"), key) is { Cut: true } r)
                    {
                        part["text"] = r.Text;
                        items++;
                    }
                }
        }
        return items == 0 ? null : (o.ToJsonString(ArchiveFile.Compact), items);
    }

    /// <summary>The output of a function call of one Codex line; null when nothing was cut.</summary>
    public static (string Line, int Items)? CodexLine(string line, string key)
    {
        if (!line.Contains("_output\"")) return null;
        if (Parse(line) is not { } o || ArchiveFile.Text(o, "type") != "response_item" || o["payload"] is not JsonObject payload
            || ArchiveFile.Text(payload, "type") is not ("function_call_output" or "custom_tool_call_output")) return null;
        var (cut, did) = Text(ArchiveFile.Text(payload, "output"), key);
        if (!did) return null;
        payload["output"] = cut;
        return (o.ToJsonString(ArchiveFile.Compact), 1);
    }

    private static JsonObject? Parse(string line)
    {
        try { return JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { return null; }
    }

    /// <summary>A jsonl file line by line; a line shorter than the threshold stays as its bytes.</summary>
    public static TrimStats Jsonl(string path, string outPath, Func<string, (string Line, int Items)?> transform)
    {
        var items = 0;
        long before, after;
        using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var output = File.Create(outPath))
        {
            before = input.Length;
            var line = new MemoryStream();
            void Emit()
            {
                var bytes = line.ToArray();
                line.SetLength(0);
                if (bytes.Length >= Threshold)
                {
                    var text = ArchiveFile.Utf8.GetString(bytes);
                    var end = text.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : text.EndsWith('\n') ? "\n" : "";
                    if (transform(text[..^end.Length]) is { } changed)
                    {
                        bytes = ArchiveFile.Utf8.GetBytes(changed.Line + end);
                        items += changed.Items;
                    }
                }
                output.Write(bytes);
            }
            var buffer = new byte[1 << 20];
            for (int read; (read = input.Read(buffer)) > 0;)
                for (var position = 0; position < read;)
                {
                    var newline = Array.IndexOf(buffer, (byte)'\n', position, read - position);
                    var end = newline < 0 ? read : newline + 1;
                    line.Write(buffer, position, end - position);
                    position = end;
                    if (newline >= 0) Emit();
                }
            if (line.Length > 0) Emit();
            after = output.Length;
        }
        return new(items, before, after);
    }

    /// <summary>A text file of tool-results: only strict UTF-8 without a NUL is cut, anything else is copied.</summary>
    public static TrimStats TextFile(string path, string outPath, string key)
    {
        var bytes = File.ReadAllBytes(path);
        string? text = null;
        if (Array.IndexOf(bytes, (byte)0) < 0)
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { }
        var (cut, did) = text is null ? ("", false) : Text(text, key);
        if (did) File.WriteAllText(outPath, cut, ArchiveFile.Utf8);
        else File.Copy(path, outPath, true);
        return new(did ? 1 : 0, bytes.Length, new FileInfo(outPath).Length);
    }
}
