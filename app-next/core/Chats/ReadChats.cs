namespace Switcher.Core;

/// <summary>A chat as the tree, the statuses and the actions see it. Activity is null when it is not known.</summary>
public sealed record ListedChat(string ChatId, string Title, string? Cwd, double? Activity, string? Parent, string? SpawnedFrom, string ProfileId = "", string? Cli = null, string? Source = null, string? DisplayParent = null,
    bool HiddenInDesktop = false, bool Archived = false);

public static class ClaudeChats
{
    /// <summary>The chats under a claude-code-sessions folder with their working folder (the claude ListChats adapter).</summary>
    public static List<ListedChat> List(string sessionRoot, string profileId = "", Action<int, int>? progress = null, CancellationToken ct = default)
    {
        var sessions = CodeSessions.List(sessionRoot, ct, progress);
        var oldLinks = sessions.Where(s => s.OldLink).Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return HiddenChats.Mark(sessions
            .Select(s => new ListedChat(s.Id, s.Title, s.Cwd, s.Activity, s.Parent, s.SpawnedFrom, profileId, s.Cli, DisplayParent: s.DisplayParent, Archived: s.Archived))
            .ToList(), oldLinks);
    }
}
