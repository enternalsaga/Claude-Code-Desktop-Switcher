namespace Switcher.Core;

/// <summary><paramref name="ParentId"/> is the chat the row is drawn under, "" at the top.</summary>
public sealed record ChatTreeRow(ListedChat Chat, int Depth, bool HasChildren, bool Collapsed, string Group, string ParentId = "");

/// <summary>
/// The chat list as a tree (src\Ui.ChatTree.ps1): project (working folder), then the session that started or forked a chat, then
/// that chat. Ids and folders ignore case.
/// </summary>
public static class ChatTree
{
    private static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;

    /// <summary>The lineage of a chat: the session that started it, else the one it was forked from; "" for neither.</summary>
    public static string ParentId(ListedChat chat) => Lineage(chat.Parent, chat.SpawnedFrom);

    private static string Lineage(string? forked, string? spawned) => !string.IsNullOrEmpty(spawned) ? spawned : forked ?? "";

    /// <summary>The chat one is drawn under: where the user put it ("Nest under") when that one is listed, else its lineage.</summary>
    internal static string Under(string chatId, string? placed, string? forked, string? spawned, HashSet<string> listed) =>
        placed is { Length: > 0 } && !Ids.Equals(placed, chatId) && listed.Contains(placed) ? placed : Lineage(forked, spawned);

    private static string DrawnUnder(ListedChat chat, HashSet<string> listed) =>
        Under(chat.ChatId, chat.DisplayParent, chat.Parent, chat.SpawnedFrom, listed);

    /// <summary>
    /// The one project key of a working folder, for the tree groups and the project filter: the full folder without a trailing
    /// backslash; "" ("no folder") for none and for every scratch workspace Claude makes. Compare ignoring case.
    /// </summary>
    public static string ProjectKey(string? cwd)
    {
        var folder = (cwd ?? "").Trim().TrimEnd('\\');
        return folder.Contains(@"\scratch-workspaces\", StringComparison.OrdinalIgnoreCase) ? "" : folder;
    }

    public static string ProjectFolder(ListedChat chat) => ProjectKey(chat.Cwd);

    /// <summary>The rows in the order to draw them. Siblings keep the order of <paramref name="chats"/>, so sort first.</summary>
    public static List<ChatTreeRow> Rows(IReadOnlyList<ListedChat> chats, IReadOnlySet<string>? collapsed = null)
    {
        var byId = new HashSet<string>(chats.Select(c => c.ChatId), Ids);
        var children = new Dictionary<string, List<ListedChat>>(Ids);
        var tops = new List<ListedChat>();
        foreach (var chat in chats)
        {
            var parent = DrawnUnder(chat, byId);
            if (parent.Length > 0 && !Ids.Equals(parent, chat.ChatId) && byId.Contains(parent)) Add(children, parent, chat);
            else tops.Add(chat);
        }

        var rows = new List<ChatTreeRow>();
        var seen = new HashSet<string>(Ids);
        void Emit(ListedChat top)
        {
            var group = ProjectFolder(top);
            var stack = new Stack<(ListedChat Chat, int Depth, string Above)>([(top, 0, "")]);
            while (stack.Count > 0)
            {
                var (chat, depth, above) = stack.Pop();
                if (!seen.Add(chat.ChatId)) continue;
                var under = children.GetValueOrDefault(chat.ChatId) ?? [];
                var closed = collapsed?.Contains(chat.ChatId) == true;
                rows.Add(new ChatTreeRow(chat, depth, under.Count > 0, closed, group, above));
                if (closed)
                {
                    foreach (var child in under) Walk(seen, children, child.ChatId);
                    continue;
                }
                for (var i = under.Count - 1; i >= 0; i--) stack.Push((under[i], depth + 1, chat.ChatId));
            }
        }

        foreach (var group in tops.GroupBy(ProjectFolder, Ids)) foreach (var top in group) Emit(top);
        // chats that are each other's parent have no top chat; they are drawn as top chats rather than lost
        foreach (var chat in chats)
            if (!seen.Contains(chat.ChatId)) Emit(chat);
        return rows;
    }

    /// <summary>The ids of these chats and of every chat under them.</summary>
    public static HashSet<string> SubtreeIds(IReadOnlyList<ListedChat> chats, IEnumerable<string> ids)
    {
        var children = new Dictionary<string, List<ListedChat>>(Ids);
        var listed = new HashSet<string>(chats.Select(c => c.ChatId), Ids);
        foreach (var chat in chats)
            if (DrawnUnder(chat, listed) is { Length: > 0 } parent) Add(children, parent, chat);
        var seen = new HashSet<string>(Ids);
        foreach (var id in ids)
            if (!string.IsNullOrEmpty(id)) Walk(seen, children, id);
        return seen;
    }

    /// <summary>Every chat of the project a chat belongs to; for a chat without a folder only it and its children. Empty when it
    /// is not listed.</summary>
    public static IReadOnlyCollection<string> GroupIds(IReadOnlyList<ListedChat> chats, string chatId)
    {
        var rows = Rows(chats);
        var me = rows.FirstOrDefault(r => Ids.Equals(r.Chat.ChatId, chatId));
        if (me is null) return [];
        if (me.Group.Length == 0) return SubtreeIds(chats, [chatId]);
        return rows.Where(r => Ids.Equals(r.Group, me.Group)).Select(r => r.Chat.ChatId).ToList();
    }

    public static string GroupHeader(string cwd, int count) =>
        $"{(string.IsNullOrEmpty(cwd) ? "No folder" : Path.GetFileName(cwd.TrimEnd('\\')))} ({count})";

    private static void Add(Dictionary<string, List<ListedChat>> children, string parent, ListedChat chat)
    {
        if (!children.TryGetValue(parent, out var list)) children[parent] = list = [];
        list.Add(chat);
    }

    // marks a chat and everything under it
    private static void Walk(HashSet<string> seen, Dictionary<string, List<ListedChat>> children, string id)
    {
        var queue = new Queue<string>([id]);
        while (queue.Count > 0)
        {
            var next = queue.Dequeue();
            if (!seen.Add(next)) continue;
            foreach (var child in children.GetValueOrDefault(next) ?? []) queue.Enqueue(child.ChatId);
        }
    }
}
