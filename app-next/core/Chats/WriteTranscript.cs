using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>One message line of a transcript, with what joining needs to know about it.</summary>
public sealed record ChatLine(string Line, string Uuid, string Parent, string Session, IReadOnlyList<string> Uses, IReadOnlyList<string> Results);

/// <summary>
/// Joining transcripts for a merge and the record of the new chat (src\Harness.ChatMerge.ps1). The transcript format is Claude
/// Code's own: a message line starts with "parentUuid" and the lines hang together by uuid.
/// </summary>
public static class ChatTranscripts
{
    private static readonly Regex FirstParent = new("^\\{\"parentUuid\":(null|\"[^\"]*\")", RegexOptions.CultureInvariant);

    private static readonly string[] OldConversation = ["previousTitles", "priorCliSessionIds", "priorCliSessionLeftAt",
        "cliSessionIdsLeftSinceAnswer", "lastAssistantCliSessionId", "lastAssistantUuid", "bridgeSessionIds", "forkedFromSessionId",
        "forkedAtMessageUuid", "spawnedFrom", "startChain", "turnOpenAt", "lastTurnEdgeAt", "interruptedByQuitAt",
        "interruptedAwaitingPerson", "interruptedUnseenResume", "interruptedByQuitFor", "interruptedAgentsOnly",
        "interruptedAtPermissionsCard", "crashCutAgents", "pendingSystemReminder", "queuedSideSessionNotes", "sideSessionNotes",
        "peerReceipts", "rewindEdges", "transcriptModelStates", "postTurnSummary", "postTurnSummaryFor", "turnWrapUp",
        "lastTurnReport", "standingAsk", "backgroundTaskSuggestions", "resolvedBackgroundTaskSuggestions", "error", "errorAt",
        "queryCrashes", "isArchived", "lastActivityAt"];

    /// <summary>The messages Claude would still load: those after the last compaction, without sub-agent side chains.</summary>
    public static List<ChatLine> Read(IEnumerable<string> lines)
    {
        var list = new List<ChatLine>();
        foreach (var line in lines)
        {
            if (!line.StartsWith("{\"parentUuid\":", StringComparison.Ordinal)) continue;
            if (Parse(line) is not { } o) continue;
            using (o)
            {
                var root = o.RootElement;
                var uuid = Text(root, "uuid");
                if (uuid.Length == 0 || root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) continue;
                if (Text(root, "type") == "system" && Text(root, "subtype") == "compact_boundary") { list.Clear(); continue; }
                var (uses, results) = Tools(root);
                list.Add(new ChatLine(line, uuid, Text(root, "parentUuid"), Text(root, "sessionId"), uses, results));
            }
        }
        return list;
    }

    /// <summary>
    /// Oldest chat first, as one transcript of <paramref name="sessionId"/>. A line already taken (a fork shares history) is not
    /// repeated, a tool call without its result is left out, and a line without its parent hangs under the line before it.
    /// </summary>
    public static List<string> Join(IReadOnlyList<IReadOnlyList<ChatLine>> chats, string sessionId)
    {
        var output = new List<string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tail = "";
        foreach (var chat in chats)
        {
            var mine = chat.Where(m => !taken.Contains(m.Uuid)).ToList();
            var uses = mine.SelectMany(m => m.Uses).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var results = mine.SelectMany(m => m.Results).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in mine)
            {
                if (taken.Contains(m.Uuid) || !m.Uses.All(results.Contains) || !m.Results.All(uses.Contains)) continue;
                var parent = m.Parent.Length > 0 && own.Contains(m.Parent) ? m.Parent : tail;
                var line = FirstParent.Replace(m.Line, "{\"parentUuid\":" + (parent.Length > 0 ? $"\"{parent}\"" : "null"), 1);
                if (m.Session.Length > 0)
                    line = line.Replace($"\"sessionId\":\"{m.Session}\"", $"\"sessionId\":\"{sessionId}\"")
                        .Replace($"\"session_id\":\"{m.Session}\"", $"\"session_id\":\"{sessionId}\"");
                output.Add(line);
                own.Add(m.Uuid);
                taken.Add(m.Uuid);
                tail = m.Uuid;
            }
        }
        return output;
    }

    /// <summary>One root, every parent resolves, no uuid twice, every tool call has its result, one session id.</summary>
    public static List<string> Problems(IEnumerable<string> lines, string sessionId)
    {
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int roots = 0, n = 0;
        foreach (var line in lines)
        {
            if (Parse(line) is not { } o) { problems.Add("a line is not JSON"); continue; }
            using (o)
            {
                var root = o.RootElement;
                if (!Text(root, "sessionId").Equals(sessionId, StringComparison.OrdinalIgnoreCase)) problems.Add("a line has another session id");
                var uuid = Text(root, "uuid");
                if (uuid.Length == 0) continue;
                n++;
                if (seen.Contains(uuid)) problems.Add("a uuid is used twice");
                var parent = Text(root, "parentUuid");
                if (parent.Length == 0) roots++;
                else if (!seen.Contains(parent)) problems.Add("a parent does not resolve");
                seen.Add(uuid);
                var (calls, answers) = Tools(root);
                uses.UnionWith(calls);
                foreach (var id in answers)
                {
                    if (!uses.Contains(id)) problems.Add("a tool result comes without its call");
                    results.Add(id);
                }
            }
        }
        if (uses.Any(id => !results.Contains(id))) problems.Add("a tool call has no result");
        if (n > 0 && roots != 1) problems.Add($"{roots} roots");
        if (n == 0) problems.Add("no message");
        return problems.Distinct().ToList();
    }

    /// <summary>
    /// The record of the new chat: the newest chat's, with new ids and title and without what belongs to the old conversation.
    /// A rebuilt chat also gives its own folder and creation time, and the keys that described the template's folder.
    /// </summary>
    public static string MergedRecord(string json, string chatId, string sessionId, string title, long activityMs,
        string? cwd = null, long? createdAt = null, IReadOnlyList<string>? dropKeys = null)
    {
        string[] gone = [.. OldConversation, .. dropKeys ?? [], .. createdAt is null ? Array.Empty<string>() : ["createdAt"]];
        var text = JsonText.RemoveTopLevelKeys(json, gone);
        foreach (var (key, value) in new[] { ("sessionId", chatId), ("cliSessionId", sessionId), ("title", title) })
            text = JsonText.SetTopLevelString(text, key, value) ?? throw new IOException($"The record of the newest chat has no {key}.");
        var added = "";
        if (!string.IsNullOrEmpty(cwd))
            foreach (var key in (string[])["cwd", "originCwd"])
            {
                if (JsonText.SetTopLevelString(text, key, cwd) is { } set) text = set;
                else added += $",\"{key}\":{JsonText.Quote(cwd)}";
            }
        if (createdAt is { } created) added += ",\"createdAt\":" + created.ToString(CultureInfo.InvariantCulture);
        return text[..text.LastIndexOf('}')].TrimEnd() + ",\"isArchived\":false,\"lastActivityAt\":" +
               activityMs.ToString(CultureInfo.InvariantCulture) + added + "}";
    }

    /// <summary>The lines of a transcript the app may still be writing.</summary>
    public static IEnumerable<string> Lines(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
        while (reader.ReadLine() is { } line) yield return line;
    }

    private static JsonDocument? Parse(string line)
    {
        try
        {
            var o = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 500 });
            if (o.RootElement.ValueKind == JsonValueKind.Object) return o;
            o.Dispose();
            return null;
        }
        catch (JsonException) { return null; }
    }

    private static string Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static (List<string> Uses, List<string> Results) Tools(JsonElement root)
    {
        var uses = new List<string>();
        var results = new List<string>();
        if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object &&
            message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object))
            {
                var type = Text(block, "type");
                if (type == "tool_use") uses.Add(Text(block, "id"));
                else if (type == "tool_result") results.Add(Text(block, "tool_use_id"));
            }
        return (uses, results);
    }
}
