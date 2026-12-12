using System.Text;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>The parent link of a record (Set-ChatParentText): spawnedFrom.sessionId. Every other byte stays.</summary>
public static class ChatParentText
{
    private static readonly Regex Tokens = new("\"[^\"\\\\]*(?:\\\\.[^\"\\\\]*)*\"|[{}\\[\\],:]", RegexOptions.CultureInvariant);

    /// <summary>"" as parent means top level. The title in the link is the parent's: what Claude shows for the link.</summary>
    public static string Set(string json, string parentId, string parentTitle)
    {
        if (parentId.Length == 0) return JsonText.RemoveTopLevelKeys(json, "spawnedFrom", "forkedFromSessionId", "displayParentSessionId");
        var span = ValueSpan(json, "spawnedFrom");
        var old = span is { } s ? json.Substring(s.Start, s.Length) : "";
        string? link = null;
        if (old.StartsWith('{'))
        {
            link = JsonText.SetTopLevelString(old, "sessionId", parentId);
            if (link is not null)
            {
                link = JsonText.RemoveTopLevelKeys(link, "userFork"); // it is no longer the fork the user made
                if (ValueSpan(link, "title") is { } t) link = link[..t.Start] + JsonText.Quote(parentTitle) + link[(t.Start + t.Length)..];
            }
        }
        link ??= $"{{\"sessionId\":{JsonText.Quote(parentId)},\"sideSession\":true,\"title\":{JsonText.Quote(parentTitle)}}}";
        // a chosen parent wins over "moved to the top level" and "Nest under", which Claude Desktop would follow instead
        json = JsonText.RemoveTopLevelKeys(json, "lineageDetached", "lineageDetachedBy", "displayParentSessionId");
        // Desktop follows a fork link before spawnedFrom: one that names another chat goes
        if (ValueSpan(json, "forkedFromSessionId") is { } fork &&
            !json.Substring(fork.Start, fork.Length).Equals(JsonText.Quote(parentId), StringComparison.OrdinalIgnoreCase))
            json = JsonText.RemoveTopLevelKeys(json, "forkedFromSessionId");
        span = ValueSpan(json, "spawnedFrom");
        if (span is { } at) return json[..at.Start] + link + json[(at.Start + at.Length)..];
        var before = json.LastIndexOf('}') - 1;
        while (char.IsWhiteSpace(json[before])) before--;
        return json[..(before + 1)] + (json[before] == '{' ? "" : ",") + "\"spawnedFrom\":" + link + json[(before + 1)..];
    }

    internal static (int Start, int Length)? ValueSpan(string json, string key)
    {
        if (!json.Contains('"' + key + '"', StringComparison.Ordinal)) return null;
        var tokens = Tokens.Matches(json);
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i].Value;
            if (t is "{" or "[") depth++;
            else if (t is "}" or "]") depth--;
            else if (depth == 1 && t == '"' + key + '"' && i + 1 < tokens.Count && tokens[i + 1].Value == ":")
            {
                var nest = 0;
                int j;
                for (j = i + 2; j < tokens.Count; j++)
                {
                    var v = tokens[j].Value;
                    if (v is "{" or "[") nest++;
                    else if (v is "}" or "]") { if (nest == 0) break; nest--; }
                    else if (v == "," && nest == 0) break;
                }
                if (j >= tokens.Count) return null;
                var start = tokens[i + 1].Index + 1;
                while (char.IsWhiteSpace(json[start])) start++;
                var end = tokens[j].Index;
                while (char.IsWhiteSpace(json[end - 1])) end--;
                return (start, end - start);
            }
        }
        return null;
    }
}

public sealed partial class ChatPipeline
{
    private const string Loop = "A chat cannot go under itself or under one of its own child sessions.";

    private List<BatchRow> PlanReparent(ChatStep step, World world)
    {
        var profile = world.Profile(step.ProfileId);
        var parent = step.ParentId ?? "";
        var chosen = step.ChatIds.ToHashSet(Same);
        var chats = profile is null ? null : world.Chats(profile);
        // decided on the tree as it was before the step: a chosen chat below a chosen one moves with it
        var rows = step.ChatIds.Select(id =>
        {
            var row = new BatchRow(step.StepId, step.Kind, id, profile?.Id ?? "", Skipped);
            if (chats is null) return row with { Reason = "no-profile" };
            if (!chats.TryGetValue(id, out var chat)) return row with { Reason = "row-gone" };
            if (chat.Consumed) return row with { Status = Superseded, Reason = chat.Why };
            if (world.Above(chats, id).Any(chosen.Contains)) return row with { Reason = "moves-with-parent" };
            if (parent.Length > 0)
            {
                if (!chats.TryGetValue(parent, out var over) || over.Consumed) return row with { Reason = "parent-gone" };
                if (Same.Equals(parent, id) || world.Above(chats, parent).Contains(id, Same)) return row with { Reason = Loop };
            }
            // a "Nest under" placement is something to clear, whatever the lineage already says
            return Same.Equals(chat.Parent, parent) && chat.DisplayParent.Length == 0
                ? row with { Reason = "unchanged" } : row with { Status = WouldDo };
        }).ToList();
        foreach (var row in rows.Where(r => r.Status == WouldDo)) (chats![row.ChatId].Parent, chats[row.ChatId].DisplayParent) = (parent, "");
        return rows;
    }

    private List<BatchRow> RunReparent(ChatStep step, List<BatchRow> rows, ChatProfile profile)
    {
        InTransaction("chat-parent", txn =>
        {
            foreach (var row in rows) SetParent(profile, row.ChatId, step.ParentId ?? "", txn);
        });
        return [];
    }

    /// <summary>Writes the parent link into every record of the chat. The title is read from the parent's record now.</summary>
    private void SetParent(ChatProfile profile, string chatId, string parentId, WriteTxn txn)
    {
        var files = Records(profile.SessionRoot, chatId);
        if (files.Count == 0) throw new IOException($"The file of {chatId} is gone.");
        var title = parentId.Length == 0 ? "" : Records(profile.SessionRoot, parentId)
            .Select(f => ChatHead.Read(f)?.FirstValue("title")).FirstOrDefault(t => t is not null) ?? "";
        foreach (var file in files) Rewrite(file, text => ChatParentText.Set(text, parentId, title), txn);
    }

    // keeps the BOM the record has; nothing is written when it changed while it was being edited
    private void Rewrite(string file, Func<string, string> change, WriteTxn txn)
    {
        var bytes = ChatReader.ReadShared(file);
        var bom = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        var text = Encoding.UTF8.GetString(bytes, bom, bytes.Length - bom);
        var changed = change(text);
        if (changed == text) return;
        if (!ChatReader.ReadShared(file).AsSpan().SequenceEqual(bytes))
            throw new IOException("The chat changed while it was being edited; it was left as it is.");
        writer.WriteBytes(file, [.. bytes[..bom], .. Encoding.UTF8.GetBytes(changed)], txn);
    }
}
