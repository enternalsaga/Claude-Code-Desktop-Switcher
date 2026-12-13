using System.Collections.Concurrent;
using Switcher.Core;

namespace Switcher;

[Bridge("allChats.list")] public sealed record AllChatsListRequest(string Harness) : IRequest<AllChatsResult>;
[Bridge("allChats.refresh")] public sealed record AllChatsRefreshRequest(string Harness) : IJobRequest<AllChatsResult>;

/// <summary>
/// A row of the merged list. <paramref name="ProfileId"/> is "" for a chat no profile has. <paramref name="Source"/> is where
/// the chat was made: "Desktop" or "CLI" (Claude), the thread's own (Codex), "App" or "IDE" (Antigravity).
/// </summary>
public sealed record AllChatRow(string Id, string Title, string When, int Depth, bool HasChildren, string Project, double? Activity,
    string ProfileId, string ProfileName, string Source, bool HiddenInDesktop = false);

/// <summary>
/// <paramref name="LoadedAt"/> is the oldest read, null while nothing was read. <paramref name="Unread"/> names the profiles
/// that are not in the list: not read yet, or their read failed.
/// </summary>
public sealed record AllChatsResult(IReadOnlyList<AllChatRow> Chats, IReadOnlyList<ChatProject> Projects, DateTime? LoadedAt,
    bool FromCache, IReadOnlyList<string> Unread);

/// <summary>One profile's part of a merged list: what was read last, the read itself, and the source of a row.</summary>
public sealed record ChatSource(string ProfileId, string ProfileName, Func<ChatSnapshot?> Cached,
    Func<CancellationToken, ChatSnapshot> Read, Func<ListedChat, string> Source);

/// <summary>
/// Every chat of a harness in one list, put together from the reads of its profiles: no scan of its own beyond the command
/// line chats of Claude, which no profile lists. Reads only.
/// </summary>
public static class AllChatsEndpoints
{
    private static ChatSnapshot? commandLine;
    /// <summary>The command line chats read last, which no profile holds.</summary>
    public static ChatSnapshot? CommandLine => commandLine;
    // starts from what the last Storage scan kept, and holds what is read after that for the run
    private static readonly Lazy<ScanCache> Records = new(() => ScanCache.Load(StorageEndpoints.Here().CachePath));

    public static void Register(Dispatcher calls, Func<string, IReadOnlyList<ChatSource>>? sources = null)
    {
        var get = sources ?? Sources;
        calls.Handle<AllChatsListRequest, AllChatsResult>(r => Task.Run(() =>
        {
            var parts = get(r.Harness).Select(s => (Source: s, Snapshot: s.Cached())).ToList();
            return Merge(parts, DateTime.Now, fromCache: true);
        }));
        calls.HandleJob<AllChatsRefreshRequest, AllChatsResult>((r, progress, cancel) =>
        {
            var all = get(r.Harness);
            var read = new ChatSnapshot?[all.Count];
            var done = 0;
            // the profiles are apart on disk, so they are read side by side
            Parallel.For(0, all.Count, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel }, i =>
            {
                try { read[i] = all[i].Read(cancel); }
                // one profile that cannot be read does not take the others with it
                catch (Exception ex) when (ex is BridgeException or IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"{r.Harness}: chats of a profile not read: {ex.GetType().Name}");
                }
                progress.Report(new CoreProgress(Interlocked.Increment(ref done), all.Count, ""));
            });
            return Task.FromResult(Merge(all.Select((s, i) => (s, read[i])).ToList(), DateTime.Now, fromCache: false));
        });
    }

    private static IReadOnlyList<ChatSource> Sources(string harness) => harness switch
    {
        "claude" => Claude(ProfilesList.Local(), StorageEndpoints.Here().Roots().ClaudeProjects, Records.Value),
        "codex" or "agy" => Others(harness),
        _ => throw new BridgeException(BridgeError.Invalid, $"no harness '{harness}'"),
    };

    // a list needs no run state, and asking Windows for the processes takes longer than reading the chats
    private static IReadOnlyList<ChatSource> Others(string harness)
    {
        var folders = InstallFolders.Current();
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var settings = new SettingsStore(Path.Combine(folders.LocalAppData, "ClaudeProfiles", "settings.json"));
        if (harness == "codex")
            return Codex(new CodexProfiles(user, settings, () => new Dictionary<string, int>(),
                new ProfileGuard(new RunningMap(new WmiProcessSource()))));
        return Antigravity(new AgyProfiles(Path.Combine(folders.LocalAppData, "Programs"), user, settings,
            _ => new AgyRunning(new Dictionary<string, int>(), false)));
    }

    /// <summary>Each profile's records are Desktop chats; the transcripts none of them lists are command line chats.</summary>
    public static IReadOnlyList<ChatSource> Claude(ProfilesList all, string projects, ScanCache records)
    {
        var profiles = all.Get(skipStatus: true).Select(p => (p.Id, p.Name, Root: all.SessionRoot(p))).ToList();
        var parts = profiles.Select(p => new ChatSource(p.Id, p.Name, () => ChatsEndpoints.Cached(p.Id),
            ct => ChatsEndpoints.ReadProfile(p.Root, p.Id, null, ct), _ => "Desktop")).ToList();
        parts.Add(new ChatSource("", "", () => commandLine,
            ct => commandLine = ChatSnapshot.Of(CliChats.List(projects, profiles.Select(p => p.Root), records, ct), DateTime.UtcNow),
            _ => "CLI"));
        return parts;
    }

    public static IReadOnlyList<ChatSource> Codex(CodexProfiles profiles) => profiles.Get()
        .Select(p => new ChatSource(p.Id, p.Name, () => CodexEndpoints.Cached(p.Id), _ => CodexEndpoints.ReadProfile(p),
            c => CodexChats.SourceName(c.Source)))
        .ToList();

    public static IReadOnlyList<ChatSource> Antigravity(AgyProfiles profiles) => profiles.Get()
        .Select(p => new ChatSource(p.Id, p.Name, () => AntigravityEndpoints.Cached(p.Id), _ => AntigravityEndpoints.ReadProfile(p),
            _ => p.Kind switch { "ide" => "IDE", "cli" => "CLI", _ => "App" }))
        .ToList();

    // each profile's tree is kept whole (a chat two of them list is a row in each), and the trees are laid out by project,
    // the newest first
    private static AllChatsResult Merge(IReadOnlyList<(ChatSource Source, ChatSnapshot? Snapshot)> parts, DateTime now, bool fromCache)
    {
        var read = parts.Where(p => p.Snapshot is not null).ToList();
        var blocks = new List<(string Project, double Activity, List<AllChatRow> Rows)>();
        foreach (var (source, snapshot) in read)
            foreach (var row in snapshot!.Tree)
            {
                var chat = row.Chat;
                if (row.Depth == 0 || blocks.Count == 0) blocks.Add((row.Group, chat.Activity ?? 0, []));
                blocks[^1].Rows.Add(new AllChatRow(chat.ChatId, chat.Title, ChatStatuses.FormatWhen(chat.Activity, now), row.Depth,
                    row.HasChildren, row.Group, chat.Activity, source.ProfileId, source.ProfileName, source.Source(chat), chat.HiddenInDesktop));
            }
        var rows = blocks.OrderByDescending(b => b.Activity)
            .GroupBy(b => b.Project, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.SelectMany(b => b.Rows.Select(r => r with { Project = g.Key })))
            .ToList();
        var projects = read.SelectMany(p => p.Snapshot!.Projects)
            .GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First() with { Count = g.Sum(p => p.Count) }, StringComparer.OrdinalIgnoreCase);
        return new AllChatsResult(
            rows.Select(r => r with { Project = projects[r.Project].Key }).ToList(),
            rows.Select(r => r.Project).Distinct(StringComparer.OrdinalIgnoreCase).Select(key => projects[key]).ToList(),
            read.Count == 0 ? null : read.Min(p => p.Snapshot!.LoadedAt), fromCache,
            parts.Where(p => p.Snapshot is null && p.Source.ProfileName.Length > 0).Select(p => p.Source.ProfileName).ToList());
    }
}
