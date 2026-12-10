namespace Switcher.Core;

public sealed record ChatInfo(string Id, string Title, string Folder, double Activity, string? Parent, string? SpawnedFrom, string Account, string Org, string ProjectKey);

/// <summary>
/// The chat list the page shows. The record rules live in <see cref="CodeSessions"/> and <see cref="ChatHead"/>; this only
/// shapes them for the bridge.
/// </summary>
public static class ChatReader
{
    /// <summary>Forgets the records read so far (hot reload, tests).</summary>
    public static void Reset() => ChatHead.Reset();

    /// <summary>Last activity first.</summary>
    public static List<ChatInfo> Read(string root, Action<int, int>? progress = null) =>
        CodeSessions.List(root, progress: progress).Select(Info).OrderByDescending(c => c.Activity).ToList();

    private static ChatInfo Info(CodeSession s) => new(s.Id, s.Title, s.Folder, s.Activity, s.Parent, s.SpawnedFrom, s.Account, s.Org, ChatTree.ProjectKey(s.Cwd));

    internal static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>A record that is not a JSON object (half written, damaged) still lists, with a placeholder title.</summary>
    public static ChatInfo Parse(string id, byte[] bytes, DateTime writtenUtc, string account, string org) =>
        Info(CodeSessions.Entry(id + ".json", id, ChatHead.Parse(bytes), writtenUtc, account, org));
}
