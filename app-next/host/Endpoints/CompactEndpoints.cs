using Switcher.Core;

namespace Switcher;

/// <summary>UI-50B: what Compact or Uncompact would do to sessions of the Storage scan. Writes nothing.</summary>
[Bridge("storage.compact.plan")] public sealed record CompactPlanRequest(IReadOnlyList<string> Keys, bool Compress) : IJobRequest<CompactPlanView>;
/// <summary>The same for rows of a chat list; no Scan is needed.</summary>
[Bridge("storage.chats.compact.plan")] public sealed record CompactChatsPlanRequest(IReadOnlyList<StorageChatPick> Chats, bool Compress) : IJobRequest<CompactPlanView>;
/// <summary>Chats: the keys come from a chat list's plan.</summary>
[Bridge("storage.compact.apply", Write = true)] public sealed record CompactApplyRequest(IReadOnlyList<string> Keys, bool Compress, bool Chats) : IJobRequest<CompactRunView>;
/// <summary>Which of these scanned sessions have a compacted file.</summary>
[Bridge("storage.compact.state")] public sealed record CompactStateRequest(IReadOnlyList<string> Keys) : IJobRequest<CompactStateView>;

/// <summary><paramref name="Keys"/>: what a run would work on. Sizes are of the picked chats now; no saving is predicted.
/// <paramref name="OrcaChats"/>: how many of the keys are Orca workers' chats, each released before it is written.</summary>
public sealed record CompactPlanView(IReadOnlyList<string> Keys, int Chats, long LogicalBytes, long DiskBytes, int Recent, int Locked,
    IReadOnlyList<CompactSkip> Skipped, int OrcaChats);

public sealed record CompactRunView(long BeforeBytes, long AfterBytes, IReadOnlyList<CompactSkip> Skipped, bool Cancelled);
public sealed record CompactStateView(IReadOnlyList<string> Compacted);

public static partial class StorageWriteEndpoints
{
    private static void RegisterCompact(Dispatcher calls, Func<StorageWriteContext> context)
    {
        calls.HandleJob<CompactPlanRequest, CompactPlanView>((r, _, cancel) => Run(() =>
        {
            var c = context();
            return CompactPlan(c, Scanned(c), r.Keys, r.Compress, cancel);
        }));
        calls.HandleJob<CompactChatsPlanRequest, CompactPlanView>((r, _, cancel) => Run(() => CompactChatsPlan(context(), r, cancel)));
        calls.HandleJob<CompactApplyRequest, CompactRunView>((r, progress, cancel) => Run(() => CompactApply(context(), r, progress, cancel)));
        calls.HandleJob<CompactStateRequest, CompactStateView>((r, _, cancel) => Run(() => new CompactStateView(
            (context().Held.Last?.Sessions ?? []).Where(s => r.Keys.Contains(s.Key)).Where(s =>
            {
                cancel.ThrowIfCancellationRequested();
                return StorageCompact.IsCompacted(s);
            }).Select(s => s.Key).ToList())));
    }

    private static CompactPlanView CompactChatsPlan(StorageWriteContext c, CompactChatsPlanRequest r, CancellationToken cancel)
    {
        var cache = ScanCache.Load(c.CachePath);
        var picks = r.Chats.Select(p => p.Harness == "agy" ? p with { Harness = "antigravity" } : p).ToList();
        var chats = StorageInventory.ForChats(c.Roots(), picks, cache, cancel);
        var missing = chats.Missing.Select(m => new StorageBlockedItem($"{m.Pick.Harness}:{m.Pick.ChatId}", m.Pick.Title, m.Reason)).ToList();
        var plan = CompactPlan(c, new(c.Chats.Merge(chats.Scan), cache, missing, Reworded), chats.Keys, r.Compress, cancel);
        return plan with { Chats = plan.Chats + missing.Count };
    }

    private static CompactPlanView CompactPlan(StorageWriteContext c, From from, IReadOnlyList<string> keys, bool compress, CancellationToken cancel)
    {
        var picked = Pick(c, from, keys, cancel);
        var compact = new StorageCompact(c.Machine());
        var preview = compact.Preview(picked.Sessions, new StorageGuardOptions(c.Running()), cancel);
        // Uncompact has no age rule, so its ready rows are those a run would take
        var ready = compress ? preview.Ready : picked.Sessions.Where(StorageCompact.IsCompacted).Select(s => s.Key).ToList();
        var skipped = (compress ? preview.Skipped : []).Concat(Unpicked(picked, from)).ToList();
        var orca = OrcaOwned(Workers(c.Orca()), picked.Sessions.Where(s => ready.Contains(s.Key)));
        return new(ready, keys.Count, preview.LogicalBytes, preview.DiskBytes, compress ? preview.Recent : 0, compress ? preview.Locked : 0,
            skipped, orca);
    }

    // rows that are gone or changed since they were listed, named by their title or key
    private static IEnumerable<CompactSkip> Unpicked(Picked picked, From from) =>
        picked.Refused.Select(x => new CompactSkip(x.Session.Title, from.Say(x.Reason)))
            .Concat(picked.Gone.Select(k => new CompactSkip(k, from.Say(StorageInventory.NoLongerThere))))
            .Concat(from.Missing.Select(m => new CompactSkip(m.Title.Length > 0 ? m.Title : m.Key, from.Say(m.Reason))));

    private static CompactRunView CompactApply(StorageWriteContext c, CompactApplyRequest r, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        var from = r.Chats
            ? new From(c.Chats.Last ?? throw new StorageException("Refresh and try again."), ScanCache.Load(c.CachePath), [], Reworded)
            : Scanned(c);
        var picked = Pick(c, from, r.Keys, cancel);
        var compact = new StorageCompact(c.Machine());
        var held = OrcaGate(c, picked.Sessions, cancel);
        var sessions = picked.Sessions.Where(s => !held.ContainsKey(s.Key)).ToList();
        // asked here, after the preview: the box may have been open for minutes
        var options = new StorageGuardOptions(c.Running());
        var result = r.Compress
            ? compact.Compact(sessions, options, progress, cancel)
            : compact.Uncompact(sessions, options, progress, cancel);
        var skipped = result.Skipped.Concat(picked.Sessions.Where(s => held.ContainsKey(s.Key)).Select(s => new CompactSkip(s.Title, from.Say(held[s.Key]))));
        return new(result.BeforeBytes, result.AfterBytes, skipped.Concat(Unpicked(picked, from)).ToList(), cancel.IsCancellationRequested);
    }
}
