using System.Text;

namespace Switcher.Core;

/// <summary>Copying a chat's record into another profile (Copy-CodeSession). The profiles share the transcript.</summary>
public static class ChatCopy
{
    private static readonly string[] OpenTurn = ["turnOpenAt", "interruptedByQuitAt", "interruptedAwaitingPerson",
        "interruptedUnseenResume", "interruptedByQuitFor", "interruptedAgentsOnly", "interruptedAtPermissionsCard", "crashCutAgents"];

    /// <summary>
    /// A chat renamed in one account only: when the target's old titles hold the source's title, the target was renamed after it
    /// and keeps its name; otherwise it takes the source's.
    /// </summary>
    public static bool TitleNeedsSync(string? sourceTitle, string? targetTitle, IEnumerable<string> targetPrevious) =>
        !string.IsNullOrEmpty(sourceTitle) && sourceTitle != targetTitle && !targetPrevious.Contains(sourceTitle, StringComparer.Ordinal);

    /// <summary>
    /// The record as it goes into the target: its account and organisation ids swapped for the target's (only where they are whole
    /// string values) and without the source's open turn.
    /// </summary>
    public static string Text(string source, string account, string org, string targetAccount, string targetOrg) =>
        JsonText.RemoveTopLevelKeys(source.Replace($"\"{account}\"", $"\"{targetAccount}\"").Replace($"\"{org}\"", $"\"{targetOrg}\""), OpenTurn);

    /// <summary>Returns copied, updated, renamed or exists.</summary>
    public static string Copy(string sourceFile, string store, SafeWriter writer, WriteTxn txn)
    {
        var dest = Path.Combine(store, Path.GetFileName(sourceFile));
        var result = "copied";
        if (File.Exists(dest))
        {
            var source = ChatHead.Read(sourceFile);
            var target = ChatHead.Read(dest);
            if (ChatHead.Activity(source, File.GetLastWriteTimeUtc(sourceFile)) <= ChatHead.Activity(target, File.GetLastWriteTimeUtc(dest)))
            {
                if (source is not null && target is not null &&
                    TitleNeedsSync(source.FirstValue("title"), target.FirstValue("title"), target.PreviousTitles) &&
                    JsonText.SetTopLevelString(Read(dest), "title", source.FirstValue("title")!) is { } renamed)
                {
                    writer.WriteText(dest, renamed, txn);
                    return "renamed";
                }
                return "exists";
            }
            result = "updated";
        }
        var org = Path.GetDirectoryName(sourceFile)!;
        var text = Text(Read(sourceFile), Path.GetFileName(Path.GetDirectoryName(org)!), Path.GetFileName(org),
            Path.GetFileName(Path.GetDirectoryName(store)!), Path.GetFileName(store));
        writer.WriteText(dest, text, txn);
        return result;
    }

    // as .NET reads a text file: a BOM is dropped, and the app may still have the file open
    private static string Read(string path)
    {
        using var reader = new StreamReader(new MemoryStream(ChatReader.ReadShared(path)), new UTF8Encoding(false), true);
        return reader.ReadToEnd();
    }
}

public sealed partial class ChatPipeline
{
    private List<BatchRow> PlanMove(ChatStep step, World world)
    {
        var target = world.Profile(step.TargetProfileId);
        return step.ChatIds.Select(id =>
        {
            var row = new BatchRow(step.StepId, step.Kind, id, target?.Id ?? "", Skipped);
            if (target is null) return row with { Reason = "no-profile" };
            if (target.Store is null) return row with { Reason = "no-chat-folder" };
            var there = world.Chats(target);
            var source = Source(world, step, target, id);
            if (source is null) return row with { Reason = there.ContainsKey(id) ? "already-listed" : "row-gone" };
            var (chat, _) = source.Value;
            if (chat.Consumed) return row with { Status = Superseded, Reason = chat.Why };

            there.TryGetValue(id, out var present);
            var what = present is null ? "copied"
                : chat.Activity > present.Activity ? "updated"
                : ChatCopy.TitleNeedsSync(chat.Title, present.Title, present.PreviousTitles) ? "renamed" : "";
            var parent = step.TargetParentId ?? "";
            if (parent.Length > 0)
            {
                if (!there.TryGetValue(parent, out var over) || over.Consumed) return row with { Reason = "parent-gone" };
                if (Same.Equals(parent, id) || world.Above(there, parent).Contains(id, Same)) return row with { Reason = Loop };
            }
            var attach = parent.Length > 0 && !Same.Equals(present?.Parent, parent);
            // nothing would be written only when a copy is there: the same one, or one used since
            if (what.Length == 0 && !attach) return row with { Reason = chat.Activity < present!.Activity ? "newer-there" : "same-there" };

            var after = what is "copied" or "updated" ? chat.Copy() : present!;
            if (what == "renamed") after.Title = chat.Title;
            if (parent.Length > 0) after.Parent = parent;
            there[id] = after;
            // only a copy or an update writes the source's record; a rename or an attach does not
            return row with { Status = WouldDo, Result = what.Length > 0 ? what : "exists", Bytes = what is "copied" or "updated" ? chat.Bytes : 0 };
        }).ToList();
    }

    // the profile a move reads from: the one the step names, else the one where the chat is newest
    private static (SimChat Chat, ChatProfile Profile)? Source(World world, ChatStep step, ChatProfile target, string id)
    {
        var from = step.ProfileId is { Length: > 0 } named
            ? world.All.Where(p => Same.Equals(p.Id, named))
            : world.All.Where(p => !Same.Equals(p.Id, target.Id));
        (SimChat Chat, ChatProfile Profile)? best = null;
        foreach (var profile in from)
            if (!Same.Equals(profile.Id, target.Id) && world.Chats(profile).TryGetValue(id, out var chat) &&
                (best is null || chat.Activity > best.Value.Chat.Activity))
                best = (chat, profile);
        return best;
    }

    private List<BatchRow> RunMove(ChatStep step, List<BatchRow> rows, ChatProfile target, IReadOnlyList<ChatProfile> all)
    {
        var done = new List<BatchRow>();
        InTransaction("copy-chat", txn =>
        {
            foreach (var row in rows)
            {
                var source = all.Where(p => !Same.Equals(p.Id, target.Id) && (step.ProfileId is not { Length: > 0 } || Same.Equals(p.Id, step.ProfileId)))
                    .SelectMany(p => Records(p.SessionRoot, row.ChatId))
                    .OrderByDescending(f => ChatHead.Activity(ChatHead.Read(f), File.GetLastWriteTimeUtc(f)))
                    .FirstOrDefault() ?? throw new IOException($"The file of {row.ChatId} is gone.");
                var what = ChatCopy.Copy(source, target.Store!, writer, txn);
                if (step.TargetParentId is { Length: > 0 } parent) SetParent(target, row.ChatId, parent, txn);
                done.Add(row with { Status = Done, Result = what });
            }
        });
        return done;
    }
}
