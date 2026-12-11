using Switcher.Core;

namespace Switcher;

/// <summary>UI-42A: storage.plan for rows of a chat list; no Scan is needed. Apply takes the keys of the plan's rows.</summary>
[Bridge("storage.chats.plan")] public sealed record StorageChatsPlanRequest(string Action, IReadOnlyList<StorageChatPick> Chats, IReadOnlyList<string> Include) : IJobRequest<StoragePlanView>;
[Bridge("storage.chats.apply", Write = true)] public sealed record StorageChatsApplyRequest(string Action, IReadOnlyList<string> Keys, IReadOnlyList<string> Include) : IJobRequest<StorageApplyView>;

public static partial class StorageWriteEndpoints
{
    private static void RegisterChats(Dispatcher calls, Func<StorageWriteContext> context)
    {
        calls.HandleJob<StorageChatsPlanRequest, StoragePlanView>((r, _, cancel) => Run(() => ChatsPlan(context(), r, cancel)));
        calls.HandleJob<StorageChatsApplyRequest, StorageApplyView>((r, progress, cancel) => Run(() => ChatsApply(context(), r, progress, cancel)));
    }

    // the chat list has no Scan button
    private static string Reworded(string reason) => reason is StorageInventory.ChangedSinceScan or StorageInventory.NoLongerThere
        ? reason.Replace("Scan again.", "Refresh and try again.") : reason;

    // the sessions of the picked rows are built now and held, so that Apply refuses whatever changed after the confirmation
    private static StoragePlanView ChatsPlan(StorageWriteContext c, StorageChatsPlanRequest r, CancellationToken cancel)
    {
        var cache = ScanCache.Load(c.CachePath);
        var picks = r.Chats.Select(p => p.Harness == "agy" ? p with { Harness = "antigravity" } : p).ToList();
        var chats = StorageInventory.ForChats(c.Roots(), picks, cache, cancel);
        var held = c.Chats.Merge(chats.Scan);
        var missing = chats.Missing.Select(m => new StorageBlockedItem($"{m.Pick.Harness}:{m.Pick.ChatId}",
            m.Pick.Title.Length > 0 ? m.Pick.Title : m.Pick.ChatId, m.Reason)).ToList();
        return Plan(c, r.Action, chats.Keys, r.Include, new(held, cache, missing, Reworded), cancel);
    }

    private static StorageApplyView ChatsApply(StorageWriteContext c, StorageChatsApplyRequest r, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        var held = c.Chats.Last ?? throw new StorageException("Refresh and try again.");
        return Apply(c, r.Action, r.Keys, r.Include, new(held, ScanCache.Load(c.CachePath), [], Reworded), progress, cancel);
    }
}
