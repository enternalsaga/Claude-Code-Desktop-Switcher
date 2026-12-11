using System.Text;

namespace Switcher.Core;

public sealed record AgyLeaf(string Path, string Text);

/// <summary>
/// A protobuf reader without a schema (Harness.Antigravity.Proto.ps1): every length-delimited field is text when it is clean
/// UTF-8, otherwise a nested message. It reads a conversation database that has no transcript.jsonl.
/// </summary>
public static class AgyProto
{
    private static readonly UTF8Encoding Strict = new(false, true);

    /// <summary>The text leaves in wire order; null when the bytes are not one well-formed message.</summary>
    public static IReadOnlyList<AgyLeaf>? Leaves(byte[] bytes)
    {
        var leaves = new List<AgyLeaf>();
        return Walk(bytes, 0, bytes.Length, "", 0, leaves) ? leaves : null;
    }

    /// <summary>The bytes of a length-delimited field, one number per level; null when it is not there.</summary>
    public static byte[]? Field(byte[] message, params int[] path)
    {
        var current = message;
        foreach (var number in path)
        {
            var found = Child(current, number);
            if (found is null) return null;
            current = found;
        }
        return current;
    }

    private static byte[]? Child(byte[] b, int number)
    {
        var p = 0;
        while (p < b.Length)
        {
            if (!Varint(b, ref p, b.Length, out var tag)) return null;
            switch (tag & 7)
            {
                case 0: if (!Varint(b, ref p, b.Length, out _)) return null; break;
                case 1: p += 8; break;
                case 5: p += 4; break;
                case 2:
                    if (!Varint(b, ref p, b.Length, out var length) || length > (ulong)(b.Length - p)) return null;
                    if ((int)(tag >> 3) == number) return b.AsSpan(p, (int)length).ToArray();
                    p += (int)length;
                    break;
                default: return null;
            }
        }
        return null;
    }

    private static bool Varint(byte[] b, ref int p, int end, out ulong value)
    {
        value = 0;
        for (var shift = 0; p < end && shift < 70; shift += 7)
        {
            var x = b[p++];
            value |= (ulong)(x & 0x7F) << shift;
            if ((x & 0x80) == 0) return true;
        }
        return false;
    }

    private static string? AsText(byte[] b, int start, int length)
    {
        if (length == 0) return null;
        try
        {
            var text = Strict.GetString(b, start, length);
            return text.Any(c => c < 0x20 && c is not ('\n' or '\r' or '\t')) ? null : text;
        }
        catch (DecoderFallbackException) { return null; }
    }

    private static bool Walk(byte[] b, int start, int end, string path, int depth, List<AgyLeaf> leaves)
    {
        var p = start;
        var mine = new List<AgyLeaf>();
        if (start == end) return false;
        while (p < end)
        {
            if (!Varint(b, ref p, end, out var tag) || tag >> 3 == 0) return false;
            var field = $"{path}/{tag >> 3}";
            switch (tag & 7)
            {
                case 0: if (!Varint(b, ref p, end, out _)) return false; break;
                case 1: if (p + 8 > end) return false; p += 8; break;
                case 5: if (p + 4 > end) return false; p += 4; break;
                case 2:
                    if (!Varint(b, ref p, end, out var length) || length > (ulong)(end - p)) return false;
                    var count = (int)length;
                    if (AsText(b, p, count) is { } text) mine.Add(new(field, text));
                    else if (depth < 12)
                    {
                        var nested = new List<AgyLeaf>();
                        if (Walk(b, p, p + count, field, depth + 1, nested)) mine.AddRange(nested);
                    }
                    p += count;
                    break;
                default: return false;
            }
        }
        leaves.AddRange(mine);
        return true;
    }

    private sealed record Step(string Role, string Name, string Field);

    // step_type to role and the field that holds the text or the tool arguments (spike S5)
    private static readonly Dictionary<long, Step> Steps = new()
    {
        [14] = new("user", "USER_INPUT", "/19/2"), [15] = new("assistant", "PLANNER_RESPONSE", "/20/1"),
        [5] = new("tool", "CODE_ACTION", "/5/4/3"), [8] = new("tool", "VIEW_FILE", "/5/4/3"), [9] = new("tool", "LIST_DIRECTORY", "/5/4/3"),
        [21] = new("tool", "RUN_COMMAND", "/5/4/3"), [127] = new("tool", "INVOKE_SUBAGENT", "/143/9/3"), [132] = new("tool", "GENERIC", "/5/4/3"),
    };

    // ERROR_MESSAGE, CHECKPOINT, CONVERSATION_HISTORY, SYSTEM_MESSAGE
    private static readonly long[] System = [17, 23, 98, 101];

    /// <summary>The entries of a conversation database, in step order, read from a copy of it.</summary>
    public static List<TranscriptEntry> Entries(string database)
    {
        var snapshot = SqliteReader.Snapshot(database);
        try
        {
            using var reader = new SqliteReader(snapshot);
            var entries = new List<TranscriptEntry>();
            foreach (var row in reader.Query("select idx, step_type, step_payload from steps order by idx"))
            {
                var type = Convert.ToInt64(row["step_type"] ?? 0L);
                if (System.Contains(type) || row["step_payload"] is not byte[] payload) continue;
                // a step type the table does not know still counts as a tool step when it carries tool-call JSON
                var step = Steps.GetValueOrDefault(type) ?? new Step("tool", $"STEP_{type}", "/5/4/3");
                var text = string.Join('\n', (Leaves(payload) ?? []).Where(l => l.Path == step.Field).Select(l => l.Text));
                if (step.Role == "tool")
                {
                    if (text.Length > 0) entries.Add(new("tool", "", null, new TranscriptTool(step.Name, AgyTranscript.ToolArgOfJson(text), "")));
                }
                else if (text.Trim().Length > 0) entries.Add(new(step.Role, text.Trim()));
            }
            return entries;
        }
        finally { SqliteReader.Remove(snapshot); }
    }
}
