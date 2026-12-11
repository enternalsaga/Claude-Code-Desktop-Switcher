using System.Text.Json;
using Switcher.Core;

namespace Switcher;

/// <summary>
/// UI-43: run a write once its profiles are closed. One of <paramref name="Plan"/> (an approved chat plan),
/// <paramref name="Rename"/> and <paramref name="Storage"/> is given.
/// </summary>
[Bridge("queue.add", Write = true, Unlocked = true)]
public sealed record QueueAddRequest(string Title, IReadOnlyList<QueueProfile> Profiles, BatchPlan? Plan = null,
    QueueRename? Rename = null, QueueStorage? Storage = null) : IRequest<QueueAdded>;
public sealed record QueueRename(string Harness, IReadOnlyList<RenameItem> Items);
public sealed record QueueStorage(string Action, IReadOnlyList<StorageChatPick> Chats);
public sealed record QueueAdded(string Id);
public sealed record QueueProfiles(IReadOnlyList<QueueProfile> Profiles);

[Bridge("queue.list")] public sealed record QueueListRequest : IRequest<QueueView>;
/// <summary>Takes a waiting or ended item off the list; a running one is asked to stop.</summary>
[Bridge("queue.cancel")] public sealed record QueueCancelRequest(string Id) : IRequest<JobCancelResult>;

/// <summary>State: waiting, running, done or failed. When it ran, the field of its kind has what a run by hand would say.</summary>
public sealed record QueueEntry(string Id, string Title, IReadOnlyList<QueueProfile> Profiles, string State, string Text,
    BatchResult? Plan, ChatsRenameResult? Rename, StorageApplyView? Storage);
public sealed record QueueView(IReadOnlyList<QueueEntry> Items);

[BridgeEvent("queue.changed")] public sealed record QueueChangedEvent(IReadOnlyList<QueueEntry> Items);

public static class QueueEndpoints
{
    public static RunQueue Register(Dispatcher calls) =>
        Register(calls, ProfileChecks.Check, RunQueue.ProcessExit, (time, cancel) => Task.Delay(time, cancel));

    public static RunQueue Register(Dispatcher calls, Func<QueueProfile, IdleResult> check, Func<int, Task> watch,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        var queue = new RunQueue(check, watch, delay, calls.Writes);
        queue.Changed += () => calls.Emit(new QueueChangedEvent(Entries(queue)));
        calls.Handle<QueueAddRequest, QueueAdded>(r => Task.Run(() => Add(calls, queue, r)));
        calls.Handle<QueueListRequest, QueueView>(_ => Task.FromResult(new QueueView(Entries(queue))));
        calls.Handle<QueueCancelRequest, JobCancelResult>(r => Task.FromResult(new JobCancelResult(queue.Cancel(r.Id))));
        return queue;
    }

    public static IReadOnlyList<QueueEntry> Entries(RunQueue queue) => queue.Items
        .Select(i => new QueueEntry(i.Id, i.Title, i.Profiles, i.State, i.Text,
            i.Result as BatchResult, i.Result as ChatsRenameResult, i.Result as StorageApplyView))
        .ToList();

    // what to wait for is worked out here: the page's word is only checked against it
    private static async Task<IReadOnlyList<QueueProfile>> WaitedFor(Dispatcher calls, QueueAddRequest r)
    {
        if (r.Plan is { } plan)
        {
            var needed = plan.WillRestart.Select(id => (Harness: "claude", Id: id))
                .Concat(plan.Rows.Where(row => row.Reason == "close-first").Select(row => plan.Steps.First(s => s.StepId == row.StepId))
                    .Select(s => (Harness: s.TargetHarness == "antigravity" ? "agy" : s.TargetHarness ?? "", Id: s.TargetProfileId ?? "")))
                .Select(p => (p.Harness, Id: p.Id.ToLowerInvariant())).ToHashSet();
            if (!needed.SetEquals(r.Profiles.Select(p => (p.Harness, Id: p.Id.ToLowerInvariant()))))
                throw new BridgeException(BridgeError.Invalid, "The plan waits for other profiles than the ones named. Preview it again.");
            return r.Profiles;
        }
        if (r.Storage is { } storage)
            return ((QueueProfiles)await calls.InvokeAsync(new StorageQueuedProfilesRequest(storage.Chats), CancellationToken.None)).Profiles;
        var rename = r.Rename!;
        if (rename.Harness != "codex")
            return ((QueueProfiles)await calls.InvokeAsync(new ChatsRenameProfilesRequest(rename.Items), CancellationToken.None)).Profiles;
        // a Codex thread is its profile's alone
        return rename.Items.Select(i => i.ProfileId).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => new QueueProfile("codex", id, r.Profiles.FirstOrDefault(p => p.Harness == "codex" && p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Name ?? id))
            .ToList();
    }

    private static async Task<QueueAdded> Add(Dispatcher calls, RunQueue queue, QueueAddRequest r)
    {
        if (new object?[] { r.Plan, r.Rename, r.Storage }.Count(x => x is not null) != 1)
            throw new BridgeException(BridgeError.Invalid, "Nothing to queue.");
        var profiles = await WaitedFor(calls, r);
        if (profiles.Count == 0) throw new BridgeException(BridgeError.Invalid, "Nothing to queue.");
        var run = r.Plan is { } plan ? Plan(calls, plan) : r.Rename is { } rename ? Rename(calls, rename) : Storage(calls, r.Storage!);
        try { return new(queue.Add(r.Title, profiles, run)); }
        catch (QueueRefusedException ex) { throw new BridgeException(BridgeError.Invalid, ex.Message); }
    }

    private static Func<CancellationToken, Task<QueueOutcome>> Plan(Dispatcher calls, BatchPlan approved)
    {
        // nothing is closed for a queued plan; a row that waited for an app to close is asked for again
        var plan = approved with
        {
            WillRestart = [],
            Rows = approved.Rows.Select(row => row.Reason == "close-first" ? row with { Status = "would-do", Reason = "" } : row).ToList(),
        };
        return async cancel =>
        {
            var result = (BatchResult)await calls.InvokeAsync(new ChatsApplyRequest(plan), cancel);
            var rows = result.Rows.Where(x => x.Status != "superseded").ToList();
            return Outcome(rows.Count(x => x.Status == "done"), rows.Count, result);
        };
    }

    private static Func<CancellationToken, Task<QueueOutcome>> Rename(Dispatcher calls, QueueRename rename) => async cancel =>
    {
        var result = rename.Harness == "codex"
            ? (ChatsRenameResult)await calls.InvokeAsync(new CodexChatsRenameRequest(rename.Items), cancel)
            : (ChatsRenameResult)await calls.InvokeAsync(new ChatsRenameRequest(rename.Items), cancel);
        return Outcome(result.Rows.Count(x => x.Status == "done"), result.Rows.Count, result);
    };

    private static Func<CancellationToken, Task<QueueOutcome>> Storage(Dispatcher calls, QueueStorage storage)
    {
        var since = DateTime.UtcNow;
        return async cancel =>
        {
            var result = (StorageApplyView)await calls.InvokeAsync(new StorageQueuedApplyRequest(storage.Action, storage.Chats, since), cancel);
            return Outcome(result.Results.Count(x => x.Status == "done"), result.Results.Count, result);
        };
    }

    private static QueueOutcome Outcome(int done, int all, object result) =>
        new(done == all, done == all ? $"{done} done." : $"{done} done, {all - done} not applied.", result);
}
