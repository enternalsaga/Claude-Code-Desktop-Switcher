using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>A re-parent as Claude Desktop writes the user's own (UI-57): "Nest under" is displayParentSessionId, and a chat another
/// one started is detached first. spawnedFrom is Desktop's history of who started the chat and is never edited, except the side link an
/// older SessionJanus made up (no taskId): Desktop hides a chat that has one, so it goes. Every other byte stays.</summary>
public static class ChatParentText
{
    private static readonly Regex Tokens = new("\"[^\"\\\\]*(?:\\\\.[^\"\\\\]*)*\"|[{}\\[\\],:]", RegexOptions.CultureInvariant);

    private const string Detached = "lineageDetached", DetachedBy = "lineageDetachedBy", Display = "displayParentSessionId",
        Forked = "forkedFromSessionId", ByTheUser = "\"lineageDetached\":true,\"lineageDetachedBy\":\"user\"";

    /// <summary>"" as parent means top level.</summary>
    public static string Set(string json, string parentId, string parentTitle)
    {
        var (origin, side, task) = StartedBy(json);
        if (side && !task)
        {
            // the made-up link leaves with what it was detached by: the placement alone says where the chat is
            json = JsonText.RemoveTopLevelKeys(json, "spawnedFrom", Detached, DetachedBy);
            (origin, side) = ("", false);
        }
        var forked = ValueSpan(json, Forked) is { } at ? json.Substring(at.Start, at.Length) : "null";
        if (parentId.Length == 0)
        {
            // a link of any kind would draw the chat under it again, so it is detached
            return origin.Length == 0 && forked == "null"
                ? JsonText.RemoveTopLevelKeys(json, Display)
                : Append(JsonText.RemoveTopLevelKeys(json, Detached, DetachedBy, Display), ByTheUser);
        }
        // Desktop follows a fork link before the rest: one that names another chat goes
        if (forked != "null" && !forked.Equals(JsonText.Quote(parentId), StringComparison.OrdinalIgnoreCase))
            json = JsonText.RemoveTopLevelKeys(json, Forked);
        // back under the chat that started it: its own link says so again
        if (origin.Equals(parentId, StringComparison.OrdinalIgnoreCase)) return JsonText.RemoveTopLevelKeys(json, Detached, DetachedBy, Display);
        var placed = $"\"{Display}\":{JsonText.Quote(parentId)}";
        // Claude Desktop moves a side session only once it is detached
        return side
            ? Append(JsonText.RemoveTopLevelKeys(json, Detached, DetachedBy, Display), ByTheUser + "," + placed)
            : Append(JsonText.RemoveTopLevelKeys(json, Display), placed);
    }

    // the chat spawnedFrom names ("" for none), whether it is a side session of it, and whether a task made it
    private static (string Origin, bool Side, bool Task) StartedBy(string json)
    {
        if (ValueSpan(json, "spawnedFrom") is not { } span || json[span.Start] != '{') return ("", false, false);
        using var link = JsonDocument.Parse(json.AsMemory(span.Start, span.Length));
        var id = link.RootElement.TryGetProperty("sessionId", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString()! : "";
        return (id, id.Length > 0 && link.RootElement.TryGetProperty("sideSession", out var side) && side.ValueKind == JsonValueKind.True,
            link.RootElement.TryGetProperty("taskId", out var by) && by.ValueKind == JsonValueKind.String);
    }

    private static string Append(string json, string members)
    {
        var before = json.LastIndexOf('}') - 1;
        while (char.IsWhiteSpace(json[before])) before--;
        return json[..(before + 1)] + (json[before] == '{' ? "" : ",") + members + json[(before + 1)..];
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
            // a chat hidden by the old link is written even where it already reads as being: that is its repair
            return !chat.OldLink && Same.Equals(chat.Parent, parent) ? row with { Reason = "unchanged" } : row with { Status = WouldDo };
        }).ToList();
        // what the reader will give once the record is written
        foreach (var row in rows.Where(r => r.Status == WouldDo)) (chats![row.ChatId].Parent, chats[row.ChatId].OldLink) = (parent, false);
        return rows;
    }

    private List<BatchRow> RunReparent(ChatStep step, List<BatchRow> rows, ChatProfile profile)
    {
        var parent = step.ParentId ?? "";
        // the tree is read again: Claude Desktop, or another plan, may have moved chats since this one was made
        var world = new World([profile], default);
        var chats = world.Chats(profile);
        if (parent.Length > 0 && world.Above(chats, parent).Append(parent).Any(rows.Select(r => r.ChatId).ToHashSet(Same).Contains))
            return rows.Select(r => r with { Status = Skipped, Reason = Loop }).ToList();
        InTransaction("chat-parent", txn =>
        {
            foreach (var row in rows) SetParent(profile, row.ChatId, parent, txn);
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
