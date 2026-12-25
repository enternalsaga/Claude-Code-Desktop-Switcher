using System.Collections.Concurrent;
using Switcher.Core;

namespace Switcher;

[Bridge("chats.list")] public sealed record ChatsListRequest(string ProfileId) : IRequest<ChatsListResult>;
[Bridge("chats.refresh")] public sealed record ChatsRefreshRequest(string ProfileId) : IJobRequest<ChatsListResult>;
[Bridge("chats.sizes")] public sealed record ChatsSizesRequest(string ProfileId) : IRequest<ChatSizesResult>;

/// <summary>Bytes on disk per chat id of the list read last; a chat with no file is left out.</summary>
public sealed record ChatSizesResult(IReadOnlyDictionary<string, long> Bytes);

/// <summary>A row of the tree, in the order to draw it. <paramref name="Project"/> is the key of the group it is drawn in.</summary>
/// <summary><paramref name="Cli"/> names the transcript it opens, <paramref name="ParentId"/> the row it is drawn under ("" at the top).</summary>
public sealed record ChatRow(string Id, string Title, string When, int Depth, bool HasChildren, string Project, double? Activity, bool HiddenInDesktop = false,
    string? Cli = null, string ParentId = "", bool Archived = false);
/// <summary>A group of the tree and an entry of the project menu. The key is the working folder, "" for none.</summary>
public sealed record ChatProject(string Key, string Name, int Count, bool Missing);
/// <summary><paramref name="LoadedAt"/> is null while the profile has not been read yet.</summary>
public sealed record ChatsListResult(IReadOnlyList<ChatRow> Chats, IReadOnlyList<ChatProject> Projects, DateTime? LoadedAt, bool FromCache);

/// <summary>What one read of a profile found; the times are put into words when it is asked for.</summary>
public sealed class ChatSnapshot
{
    private readonly IReadOnlyList<ChatTreeRow> rows;
    private readonly IReadOnlyList<ChatProject> projects;
    private readonly DateTime loadedAt;

    private ChatSnapshot(IReadOnlyList<ChatTreeRow> rows, IReadOnlyList<ChatProject> projects, DateTime loadedAt) =>
        (this.rows, this.projects, this.loadedAt) = (rows, projects, loadedAt);

    /// <summary>Asks the disk whether each folder is still there, so it belongs in the background.</summary>
    public static ChatSnapshot Of(IReadOnlyList<ListedChat> chats, DateTime loadedAtUtc)
    {
        var rows = ChatTree.Rows(chats.OrderByDescending(c => c.Activity).ToList());
        var missing = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var projects = rows.GroupBy(r => r.Group, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var key = g.First().Group;
            // a top chat of the group is one whose own folder is the key
            var own = g.First(r => ChatTree.ProjectFolder(r.Chat).Equals(key, StringComparison.OrdinalIgnoreCase)).Chat;
            var gone = key.Length > 0 && ChatStatuses.Of(own, "claude", null, null, missing).CwdMissing;
            return new ChatProject(key, key.Length == 0 ? "No folder" : Path.GetFileName(key), g.Count(), gone);
        }).ToList();
        return new ChatSnapshot(rows, projects, loadedAtUtc);
    }

    public IEnumerable<ListedChat> Chats => rows.Select(r => r.Chat);

    /// <summary>The rows in the order of the tree, and its groups, for the merged read.</summary>
    public IReadOnlyList<ChatTreeRow> Tree => rows;
    public IReadOnlyList<ChatProject> Projects => projects;
    public DateTime LoadedAt => loadedAt;

    public ChatsListResult Result(DateTime now, bool fromCache)
    {
        var keys = projects.ToDictionary(p => p.Key, p => p.Key, StringComparer.OrdinalIgnoreCase);
        var chats = rows.Select(r => new ChatRow(
            r.Chat.ChatId, r.Chat.Title, ChatStatuses.FormatWhen(r.Chat.Activity, now), r.Depth, r.HasChildren, keys[r.Group], r.Chat.Activity, r.Chat.HiddenInDesktop,
            r.Chat.Cli, r.ParentId, r.Chat.Archived)).ToList();
        return new ChatsListResult(chats, projects, loadedAt, fromCache);
    }
}

/// <summary>The Claude chats of a profile: what was read last at once, and a job that reads again.</summary>
public static class ChatsEndpoints
{
    private static readonly ConcurrentDictionary<string, ChatSnapshot> Read = new(StringComparer.OrdinalIgnoreCase);
    // what the sizes need of every profile's records, read once a run; starts from what the last Storage scan kept
    private static readonly Lazy<ScanCache> Records = new(() => ScanCache.Load(StorageEndpoints.Here().CachePath));

    public static void Register(Dispatcher calls)
    {
        calls.Handle<ChatsListRequest, ChatsListResult>(r => Task.FromResult(
            Read.TryGetValue(r.ProfileId, out var snapshot) ? snapshot.Result(DateTime.Now, fromCache: true) : new ChatsListResult([], [], null, false)));
        calls.HandleJob<ChatsRefreshRequest, ChatsListResult>((r, progress, cancel) => Task.FromResult(Refresh(r.ProfileId, progress, cancel)));
        calls.Handle<ChatsSizesRequest, ChatSizesResult>(r => Task.Run(() => Sizes(Read, r.ProfileId, chats =>
        {
            var roots = StorageEndpoints.Here().Roots();
            return StorageInventory.ClaudeSizes(roots.ClaudeProjects, chats.Where(c => !string.IsNullOrEmpty(c.Cli)).Select(c => (c.ChatId, c.Cli!)),
                roots.ClaudeProfiles, Records.Value);
        })));
    }

    /// <summary>The sizes of the chats of a profile's list; none while it has not been read.</summary>
    public static ChatSizesResult Sizes(ConcurrentDictionary<string, ChatSnapshot> read, string profileId,
        Func<IEnumerable<ListedChat>, Dictionary<string, long>> measure) =>
        new(read.TryGetValue(profileId, out var snapshot) ? measure(snapshot.Chats) : new Dictionary<string, long>());

    private static ChatsListResult Refresh(string profileId, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        var (all, profile) = AppEndpoints.Find(profileId);
        return ReadProfile(all.SessionRoot(profile), profile.Id, (done, total) => progress.Report(new CoreProgress(done, total, "")), cancel)
            .Result(DateTime.Now, fromCache: false);
    }

    /// <summary>The list of a profile read last, or null.</summary>
    public static ChatSnapshot? Cached(string profileId) => Read.GetValueOrDefault(profileId);

    /// <summary>Reads a profile's chats and keeps them: the one read, of this page and of the merged one.</summary>
    public static ChatSnapshot ReadProfile(string sessionRoot, string profileId, Action<int, int>? progress, CancellationToken cancel)
    {
        var snapshot = ChatSnapshot.Of(ClaudeChats.List(sessionRoot, profileId, progress, cancel), DateTime.UtcNow);
        Read[profileId] = snapshot;
        return snapshot;
    }
}
