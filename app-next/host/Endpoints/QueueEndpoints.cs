using System.Text.Json;
using Switcher.Core;

namespace Switcher;

/// <summary>
/// UI-43: run a write once its profiles are closed. One of <paramref name="Plan"/> (an approved chat plan),
/// <paramref name="Rename"/>, <paramref name="Storage"/> and <paramref name="Relocate"/> (UI-47B) is given.
/// </summary>
[Bridge("queue.add", Write = true, Unlocked = true)]
public sealed record QueueAddRequest(string Title, IReadOnlyList<QueueProfile> Profiles, BatchPlan? Plan = null,
    QueueRename? Rename = null, QueueStorage? Storage = null, QueueRelocate? Relocate = null) : IRequest<QueueAdded>;
public sealed record QueueRename(string Harness, IReadOnlyList<RenameItem> Items);
/// <summary>UI-47B: chats to point at <paramref name="Folder"/> once their profiles are closed; every guard is asked again then.</summary>
public sealed record QueueRelocate(string Harness, IReadOnlyList<RelocateItem> Items, string Folder);
public sealed record QueueStorage(string Action, IReadOnlyList<StorageChatPick> Chats);
public sealed record QueueAdded(string Id);
public sealed record QueueProfiles(IReadOnlyList<QueueProfile> Profiles);

[Bridge("queue.list")] public sealed record QueueListRequest : IRequest<QueueView>;
/// <summary>Takes a waiting or ended item off the list; a running one is asked to stop.</summary>
[Bridge("queue.cancel")] public sealed record QueueCancelRequest(string Id) : IRequest<JobCancelResult>;

/// <summary>State: waiting, running, done or failed. When it ran, the field of its kind has what a run by hand would say.</summary>
public sealed record QueueEntry(string Id, string Title, IReadOnlyList<QueueProfile> Profiles, string State, string Text,
    BatchResult? Plan, ChatsRenameResult? Rename, StorageApplyView? Storage, ChatsRelocateResult? Relocate = null);
public sealed record QueueView(IReadOnlyList<QueueEntry> Items);

[BridgeEvent("queue.changed")] public sealed record QueueChangedEvent(IReadOnlyList<QueueEntry> Items);

/// <summary>UI-44: what the last run left in the file. Nothing of it runs until each item is answered.</summary>
public sealed record QueuePendingEntry(string Id, string Title, IReadOnlyList<QueueProfile> Profiles, DateTime QueuedAt);
public sealed record QueuePendingView(IReadOnlyList<QueuePendingEntry> Items, string? Note);
[Bridge("queue.pending")] public sealed record QueuePendingRequest : IRequest<QueuePendingView>;

/// <summary>Run: queues the saved item again (one, or all when Id is null) as a new request, keeping the time it was first queued.</summary>
[Bridge("queue.resume", Write = true, Unlocked = true)] public sealed record QueueResumeRequest(string? Id) : IRequest<QueueResumed>;
/// <summary>Refused: why an item could not be queued; it stays on the list unless it could not be read at all.</summary>
public sealed record QueueResumed(int Queued, IReadOnlyList<string> Refused);

[Bridge("queue.discard")] public sealed record QueueDiscardRequest(string? Id) : IRequest<QueueDiscarded>;
public sealed record QueueDiscarded(int Count);

public static class QueueEndpoints
{
    public static RunQueue Register(Dispatcher calls) =>
        Register(calls, ProfileChecks.Check, RunQueue.ProcessExit, (time, cancel) => Task.Delay(time, cancel),
            new QueueStore(Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles", ".switcher", "queue.json")));

    // store: null keeps nothing (tests)
    public static RunQueue Register(Dispatcher calls, Func<QueueProfile, IdleResult> check, Func<int, Task> watch,
        Func<TimeSpan, CancellationToken, Task> delay, QueueStore? store = null)
    {
        var queue = new RunQueue(check, watch, delay, calls.Writes, store);
        queue.Changed += () => calls.Emit(new QueueChangedEvent(Entries(queue)));
        calls.Handle<QueueAddRequest, QueueAdded>(r => Task.Run(() => Add(calls, queue, r)));
        calls.Handle<QueueListRequest, QueueView>(_ => Task.FromResult(new QueueView(Entries(queue))));
        calls.Handle<QueueCancelRequest, JobCancelResult>(r => Task.FromResult(new JobCancelResult(queue.Cancel(r.Id))));
        calls.Handle<QueuePendingRequest, QueuePendingView>(_ => Task.Run(() =>
            new QueuePendingView(queue.Pending.Select(p => new QueuePendingEntry(p.Id, p.Title, p.Profiles, p.QueuedAt)).ToList(), queue.Note)));
        calls.Handle<QueueResumeRequest, QueueResumed>(r => Task.Run(() => Resume(calls, queue, r.Id)));
        calls.Handle<QueueDiscardRequest, QueueDiscarded>(r => Task.Run(() => new QueueDiscarded(queue.Discard(r.Id))));
        return queue;
    }

    // the same path as queue.add, with the profiles worked out again; a saved item that cannot be read is dropped
    private static async Task<QueueResumed> Resume(Dispatcher calls, RunQueue queue, string? id)
    {
        var refused = new List<string>();
        var queued = 0;
        foreach (var saved in queue.Pending.Where(p => id is null || p.Id == id))
        {
            try
            {
                var request = saved.Payload.Deserialize<QueueAddRequest>(BridgeJson.Options);
                if (request is null) throw new JsonException("empty");
                await Add(calls, queue, request, saved.QueuedAt, saved.Id);
                queued++;
            }
            catch (JsonException)
            {
                queue.Discard(saved.Id);
                refused.Add($"{saved.Title}: it could not be read and was dropped.");
            }
            catch (BridgeException ex)
            {
                refused.Add($"{saved.Title}: {ex.Message}");
            }
        }
        return new QueueResumed(queued, refused);
    }

    public static IReadOnlyList<QueueEntry> Entries(RunQueue queue) => queue.Items
        .Select(i => new QueueEntry(i.Id, i.Title, i.Profiles, i.State, i.Text,
            i.Result as BatchResult, i.Result as ChatsRenameResult, i.Result as StorageApplyView, i.Result as ChatsRelocateResult))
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
        if (r.Relocate is { } relocate)
            return relocate.Harness != "codex"
                ? ((QueueProfiles)await calls.InvokeAsync(new ChatsRelocateProfilesRequest(relocate.Items), CancellationToken.None)).Profiles
                : CodexProfiles(relocate.Items.Select(i => i.ProfileId), r);
        var rename = r.Rename!;
        if (rename.Harness != "codex")
            return ((QueueProfiles)await calls.InvokeAsync(new ChatsRenameProfilesRequest(rename.Items), CancellationToken.None)).Profiles;
        return CodexProfiles(rename.Items.Select(i => i.ProfileId), r);
    }

    // a Codex thread is its profile's alone
    private static List<QueueProfile> CodexProfiles(IEnumerable<string> ids, QueueAddRequest r) =>
        ids.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => new QueueProfile("codex", id, r.Profiles.FirstOrDefault(p => p.Harness == "codex" && p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Name ?? id))
            .ToList();

    // queuedAt and resumes: a saved item run again keeps the time it was first queued and replaces its entry in the file
    private static async Task<QueueAdded> Add(Dispatcher calls, RunQueue queue, QueueAddRequest r, DateTime? queuedAt = null, string? resumes = null)
    {
        if (new object?[] { r.Plan, r.Rename, r.Storage, r.Relocate }.Count(x => x is not null) != 1)
            throw new BridgeException(BridgeError.Invalid, "Nothing to queue.");
        var profiles = await WaitedFor(calls, r);
        if (profiles.Count == 0) throw new BridgeException(BridgeError.Invalid, "Nothing to queue.");
        var since = queuedAt ?? DateTime.UtcNow;
        var run = r.Plan is { } plan ? Plan(calls, plan) : r.Rename is { } rename ? Rename(calls, rename)
            : r.Relocate is { } relocate ? Relocate(calls, relocate) : Storage(calls, r.Storage!, since);
        // chat titles, ids and paths only: what the page sent, with the profiles the host worked out
        var payload = JsonSerializer.SerializeToNode(r with { Profiles = profiles }, BridgeJson.Options)!;
        try { return new(queue.Add(r.Title, profiles, run, payload, since, resumes)); }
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

    // the button's own calls, so every guard is asked again now: a folder that came back is refused as it is by hand
    private static Func<CancellationToken, Task<QueueOutcome>> Relocate(Dispatcher calls, QueueRelocate relocate) => async cancel =>
    {
        ChatsRelocateResult result;
        if (relocate.Harness == "codex")
        {
            var codex = (CodexRelocateResult)await calls.InvokeAsync(
                new CodexChatsRelocateRequest(relocate.Items.Select(i => new CodexThreadRef(i.ProfileId, i.ChatId)).ToList(), relocate.Folder), cancel);
            result = new ChatsRelocateResult(codex.Rows.Select(x => new RelocateResult(x.ProfileId, x.ChatId, x.Status, x.Reason, OldFolder: x.OldFolder)).ToList());
        }
        else result = (ChatsRelocateResult)await calls.InvokeAsync(new ChatsRelocateRequest(relocate.Items, relocate.Folder), cancel);
        return Outcome(result.Rows.Count(x => x.Status == "done"), result.Rows.Count, result);
    };

    // since: when it was queued; chats that got new messages after it are left alone
    private static Func<CancellationToken, Task<QueueOutcome>> Storage(Dispatcher calls, QueueStorage storage, DateTime since)
    {
        return async cancel =>
        {
            var result = (StorageApplyView)await calls.InvokeAsync(new StorageQueuedApplyRequest(storage.Action, storage.Chats, since), cancel);
            return Outcome(result.Results.Count(x => x.Status == "done"), result.Results.Count, result);
        };
    }

    private static QueueOutcome Outcome(int done, int all, object result) =>
        new(done == all, done == all ? $"{done} done." : $"{done} done, {all - done} not applied.", result);
}
