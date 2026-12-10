namespace Switcher.Core;

/// <summary>A chat as the tree, the statuses and the actions see it. Activity is null when it is not known.</summary>
public sealed record ListedChat(string ChatId, string Title, string? Cwd, double? Activity, string? Parent, string? SpawnedFrom, string ProfileId = "");

public static class ClaudeChats
{
    private static readonly string[] CwdNames = ["cwd", "originCwd", "workingDirectory"];

    /// <summary>The chats under a claude-code-sessions folder with their working folder (the claude ListChats adapter).</summary>
    public static List<ListedChat> List(string sessionRoot, string profileId = "", Action<int, int>? progress = null, CancellationToken ct = default) =>
        CodeSessions.List(sessionRoot, ct, progress)
            .Select(s => new ListedChat(s.Id, s.Title, ChatHead.Read(s.File)?.FirstValue(CwdNames), s.Activity, s.Parent, s.SpawnedFrom, profileId))
            .ToList();
}
