using Switcher.Core;

namespace Switcher;

/// <summary>
/// UI-43: a Storage action that waited for its profiles to close. The sessions are built anew, so what appeared while the app
/// closed is covered; a chat with a message after <paramref name="Since"/> (when it was queued) is left alone.
/// </summary>
[Bridge("storage.queued.apply", Write = true)]
public sealed record StorageQueuedApplyRequest(string Action, IReadOnlyList<StorageChatPick> Chats, DateTime Since) : IJobRequest<StorageApplyView>;

/// <summary>UI-43: the profiles a queued action on these chats waits for: every one that lists any of them.</summary>
[Bridge("storage.queued.profiles")]
public sealed record StorageQueuedProfilesRequest(IReadOnlyList<StorageChatPick> Chats) : IRequest<QueueProfiles>;

/// <summary>The profiles whose being open is all that keeps a row, and the row as a chat list names it.</summary>
public sealed record StorageWait(IReadOnlyList<QueueProfile> Profiles, StorageChatPick Pick);

public static partial class StorageWriteEndpoints
{
    private const string NewMessages = "New messages since you queued it.";

    private static void RegisterQueued(Dispatcher calls, Func<StorageWriteContext> context)
    {
        calls.Handle<StorageQueuedProfilesRequest, QueueProfiles>(r => Task.Run(() => Profiles(context(), r.Chats)));
        calls.HandleJob<StorageQueuedApplyRequest, StorageApplyView>((r, progress, cancel) => Run(() => QueuedApply(context(), r, progress, cancel)));
    }

    private static StorageInventoryResult Fresh(StorageWriteContext c, IReadOnlyList<StorageChatPick> chats, ScanCache cache,
        CancellationToken cancel, out StorageChats found)
    {
        var picks = chats.Select(p => p.Harness == "agy" ? p with { Harness = "antigravity" } : p).ToList();
        found = StorageInventory.ForChats(c.Roots(), picks, cache, cancel);
        return found.Scan;
    }

    private static QueueProfiles Profiles(StorageWriteContext c, IReadOnlyList<StorageChatPick> chats) =>
        new(Fresh(c, chats, ScanCache.Load(c.CachePath), default, out _).Sessions
            .SelectMany(s => s.Profiles.Select(p => new QueueProfile(s.Harness == "antigravity" ? "agy" : s.Harness, p.Id, p.Name)))
            .DistinctBy(p => (p.Harness, p.Id.ToLowerInvariant())).ToList());

    private static StorageApplyView QueuedApply(StorageWriteContext c, StorageQueuedApplyRequest r, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        var cache = ScanCache.Load(c.CachePath);
        Fresh(c, r.Chats, cache, cancel, out var chats);
        var since = new DateTimeOffset(DateTime.SpecifyKind(r.Since, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        var newer = chats.Scan.Sessions.Where(s => StorageInventory.LastMessage(s) > since).ToList();
        var keys = chats.Keys.Except(newer.Select(s => s.Key)).ToList();
        var skipped = newer.Select(s => new StorageResultItem(s.Key, s.Title, "skipped", NewMessages))
            .Concat(chats.Missing.Select(m => new StorageResultItem($"{m.Pick.Harness}:{m.Pick.ChatId}",
                m.Pick.Title.Length > 0 ? m.Pick.Title : m.Pick.ChatId, "skipped", StorageInventory.NoLongerThere)))
            .ToList();
        if (keys.Count == 0) return new(skipped, false);
        // every row was queued because its app was open, so its recent use is that app's: the user was told so
        var done = Apply(c, r.Action, keys, keys, new(chats.Scan, cache, [], reason => reason), progress, cancel);
        return done with { Results = skipped.Concat(done.Results).ToList() };
    }

    /// <summary>
    /// What a refused row can wait for: it is checked again as if its open profiles were closed. Null when that does not let
    /// it through, or when they are not what refused it. <paramref name="refusal"/> is the same check of any other kind.
    /// </summary>
    private static StorageWait? Waitable(StorageSession s, string why, StorageGuardOptions options,
        Func<StorageGuardOptions, bool, string> refusal)
    {
        var running = options.Running ?? new StorageRunning();
        var open = running.Of(s.Harness);
        var closing = s.Profiles.Where(p => open.Contains(p.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        // the queue does not watch Cockpit's instances
        if (closing.Count == 0 || closing.Any(p => CockpitInstances.IsCockpit(p.Id))) return null;
        IReadOnlyList<string> rest = open.Where(id => !closing.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).ToList();
        var closed = options with
        {
            Running = s.Harness switch
            {
                "claude" => running with { Claude = rest },
                "codex" => running with { Codex = rest },
                _ => running with { Antigravity = rest },
            },
        };
        // the same answer with them closed: they are not what refused it
        if (refusal(closed, true) == why) return null;
        var recentToo = closed with { IncludeRecent = (options.IncludeRecent ?? []).Append(s.Key).ToList() };
        if (refusal(recentToo, true) != "") return null;
        var harness = s.Harness == "antigravity" ? "agy" : s.Harness;
        return new(closing.Select(p => new QueueProfile(harness, p.Id, p.Name)).ToList(), PickOf(s, harness));
    }

    // a Claude Desktop row is named by its record, every other row by its session
    private static StorageChatPick PickOf(StorageSession s, string harness)
    {
        var profile = s.Profiles.Count > 0 ? s.Profiles[0].Id : "";
        var record = harness == "claude"
            ? s.Parts.FirstOrDefault(p => p.Role == "profile-meta" && profile.Equals(p.ProfileId, StringComparison.OrdinalIgnoreCase))
            : null;
        return new(harness, record is null && harness == "claude" ? "" : profile,
            record is null ? s.Id : Path.GetFileNameWithoutExtension(record.Path), s.Title);
    }
}
