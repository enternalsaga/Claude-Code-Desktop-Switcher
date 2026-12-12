namespace Switcher.Core;

/// <summary>
/// The chats Claude Desktop may not show (UI-57). Its sidebar leaves out, and does not move to the top level, a chat whose parent
/// link it rejects: the side-session link an older SessionJanus wrote (no taskId), a loop of parents, and what hangs under either.
/// </summary>
internal static class HiddenChats
{
    /// <summary>A record with the old writer's link that the user has not placed since.</summary>
    public static bool OldLink(ChatHead? head) =>
        head?.SpawnedFrom is { } link && link.Values.GetValueOrDefault("sideSession") is true && link.FirstValue("sessionId") is not null
        && link.FirstValue("taskId") is null && head.Values.GetValueOrDefault("lineageDetached") is not true
        && head.FirstValue("displayParentSessionId") is null;

    public static List<ListedChat> Mark(List<ListedChat> chats, IReadOnlySet<string> oldLinks)
    {
        var ids = StringComparer.OrdinalIgnoreCase;
        var listed = chats.Select(c => c.ChatId).ToHashSet(ids);
        var parents = new Dictionary<string, string>(ids);
        foreach (var chat in chats) parents[chat.ChatId] = ChatTree.Under(chat.ChatId, chat.DisplayParent, chat.Parent, chat.SpawnedFrom, listed);
        bool Hidden(string id)
        {
            var seen = new HashSet<string>(ids);
            for (var at = id; seen.Add(at); at = parents[at])
            {
                if (oldLinks.Contains(at)) return true;
                if (!listed.Contains(parents[at])) return false;
            }
            return true; // the way up came round: a loop
        }
        return chats.Select(c => Hidden(c.ChatId) ? c with { HiddenInDesktop = true } : c).ToList();
    }
}
