using Switcher.Core;

namespace Switcher;

/// <summary>UI-51C: what Orca's Workspace Cleanup would remove now; it removes nothing.</summary>
[Bridge("storage.orca.cleanup.preview")] public sealed record OrcaCleanupPreviewRequest : IJobRequest<OrcaCleanupPreview>;
/// <summary>UI-51: Orca's workers, matched to the sessions of the last Scan, and what Orca takes on disk.</summary>
[Bridge("storage.orca.view")] public sealed record OrcaViewRequest : IJobRequest<OrcaView>;
/// <summary>The conversation ids of Orca's workers, for the Orca label of chat rows.</summary>
[Bridge("storage.orca.labels")] public sealed record OrcaLabelsRequest : IJobRequest<OrcaLabels>;
/// <summary>Releases the workers and deletes their transcripts with Delete's own guards.</summary>
[Bridge("storage.orca.clean", Write = true)] public sealed record OrcaCleanRequest(IReadOnlyList<string> Ids) : IJobRequest<StorageApplyView>;
[Bridge("storage.orca.worktree.remove", Write = true)] public sealed record OrcaWorktreeRemoveRequest(string WorktreeId) : IJobRequest<StorageApplyView>;

/// <summary>UI-53: what Orca's worktrees take on disk, for the Orca row of "Storage by profile".</summary>
[Bridge("storage.orca.size")] public sealed record OrcaSizeRequest : IJobRequest<OrcaSizeView>;
public sealed record OrcaSizeView(int Worktrees, long Bytes);

/// <summary><paramref name="Keys"/>: the inventory sessions of its conversation; none: no transcript to clean. Bytes: null without them.</summary>
public sealed record OrcaRow(string Id, string Name, string Role, string Project, string State, string Harness, long? Bytes,
    IReadOnlyList<string> Keys, string Workspace, string RunId);

/// <summary><paramref name="Blocked"/>: why it cannot be removed, "" when it can.</summary>
public sealed record OrcaWorktreeRow(string Id, string Path, string Blocked);

/// <summary><paramref name="Off"/>: why nothing can be cleaned now, "" when Orca answers. <paramref name="Problem"/>: why the workers are not listed.</summary>
public sealed record OrcaView(IReadOnlyList<OrcaRow> Workers, IReadOnlyList<OrcaData> Data, IReadOnlyList<OrcaWorktreeRow> Worktrees,
    string Problem, string Off, OrcaCleanupReport Cleanup, OrcaToggles Toggles);

public sealed record OrcaLabels(IReadOnlyList<string> Ids);

public static partial class StorageWriteEndpoints
{
    public static void RegisterOrca(Dispatcher calls, Func<StorageWriteContext> context)
    {
        OrcaHost Host() => context().Orca() ?? throw new StorageException("Orca is not installed on this computer.");
        calls.HandleJob<OrcaViewRequest, OrcaView>((_, _, cancel) => Run(() => OrcaList(context(), Host(), cancel)));
        calls.HandleJob<OrcaCleanupPreviewRequest, OrcaCleanupPreview>((_, _, cancel) => Run(() => Cleaner(Host()).Preview(cancel)));
        calls.HandleJob<OrcaLabelsRequest, OrcaLabels>((_, _, _) => Run(() => new OrcaLabels(context().Orca() is { } host
            ? OrcaWorkers.Read(host.DataDir, host.HandoffDir).Workers.Select(w => w.ProviderId).Where(id => id.Length > 0).ToList()
            : [])));
        calls.HandleJob<OrcaSizeRequest, OrcaSizeView>((_, _, cancel) => Run(() => OrcaSize(context().Orca(), cancel)));
        calls.HandleJob<OrcaCleanRequest, StorageApplyView>((r, progress, cancel) => Run(() => OrcaRemove(context(), Host(), r, progress, cancel)));
        calls.HandleJob<OrcaWorktreeRemoveRequest, StorageApplyView>((r, _, _) => Run(() => OrcaRemoveWorktree(Host(), r)));
    }

    private static OrcaClean Cleaner(OrcaHost host) => new(host.Cli, host.Git, host.Workspaces);

    private static bool Owns(OrcaWorker worker, StorageSession s) => worker.ProviderId.Length > 0
        && s.Harness == worker.Harness && s.Id.Equals(worker.ProviderId, StringComparison.OrdinalIgnoreCase);

    // the transcripts are the inventory's rows, so that none is counted twice
    private static List<StorageSession> Transcripts(StorageWriteContext c, OrcaWorker worker) =>
        (c.Held.Last?.Sessions ?? []).Where(s => Owns(worker, s)).ToList();

    // the worktrees Orca's workers have under its workspaces folder, one entry each
    private static IEnumerable<IGrouping<string, OrcaWorker>> Worktrees(OrcaHost host, OrcaListing listing) => listing.Workers
        .Where(w => w.WorktreeId.Length > 0 && StorageGuard.PathAllowed(w.Workspace, [host.Workspaces]) && Directory.Exists(w.Workspace))
        .GroupBy(w => w.Workspace, StringComparer.OrdinalIgnoreCase);

    private static OrcaSizeView OrcaSize(OrcaHost? host, CancellationToken cancel)
    {
        if (host is null) return new(0, 0);
        var folders = Worktrees(host, OrcaWorkers.Read(host.DataDir, host.HandoffDir)).Select(g => g.Key).ToList();
        var bytes = 0L;
        foreach (var file in folders.SelectMany(folder => DirMeasure.Files(folder, cancel)))
        {
            // a file of a running worker may be gone between the listing and the look
            try { bytes += file.Length; }
            catch (IOException) { }
        }
        cancel.ThrowIfCancellationRequested();
        return new(folders.Count, bytes);
    }

    // ---- the gate (UI-53) ----------------------------------------------------------------------------------------------------

    // the cause is the one the Orca page shows
    private static string OrcaUnknown(string cause) => $"Orca's data can't be read ({cause}): can't tell which chats are Orca's.";

    // null: there is no Orca here, or it never had a worker
    private static OrcaListing? Workers(OrcaHost? host) =>
        host is not null && File.Exists(Path.Combine(host.DataDir, "orchestration.db")) ? OrcaWorkers.Read(host.DataDir, host.HandoffDir) : null;

    // a worker may be touched only once it is at rest now and released: "" or why not
    private static string Settle(OrcaClean cleaner, OrcaWorker worker) =>
        cleaner.Blocked(worker) is { Length: > 0 } why ? why : cleaner.Release(worker);

    /// <summary>Before a shared action writes: each Orca worker owning a picked chat is released, once. Key -> why it is left alone.</summary>
    private static Dictionary<string, string> OrcaGate(StorageWriteContext c, IReadOnlyList<StorageSession> sessions, CancellationToken cancel)
    {
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var host = c.Orca();
        if (sessions.Count == 0 || Workers(host) is not { } listing) return refused;
        if (listing.Problem.Length > 0) return sessions.ToDictionary(s => s.Key, _ => OrcaUnknown(listing.Problem), StringComparer.Ordinal);
        var cleaner = Cleaner(host!);
        foreach (var worker in listing.Workers)
        {
            var owned = sessions.Where(s => Owns(worker, s)).ToList();
            if (owned.Count == 0) continue;
            // a stop leaves the rest unreleased, so they are left alone too
            var why = cancel.IsCancellationRequested ? "Stopped before it was released in Orca." : Settle(cleaner, worker);
            if (why.Length > 0)
                foreach (var s in owned) refused[s.Key] = why;
        }
        return refused;
    }

    private static int OrcaOwned(OrcaListing? listing, IEnumerable<StorageSession> sessions) =>
        listing is null ? 0 : sessions.Count(s => listing.Workers.Any(w => Owns(w, s)));

    // what a plan says of Orca: it only reads Orca's data, and asks Orca nothing
    private static string OrcaNote(StorageWriteContext c, IReadOnlyList<StorageSession> sessions)
    {
        if (Workers(c.Orca()) is not { } listing) return "";
        if (listing.Problem.Length > 0) return OrcaUnknown(listing.Problem);
        var n = OrcaOwned(listing, sessions);
        return n == 0 ? "" : $"{n} of them {(n == 1 ? "is an Orca worker's chat" : "are Orca workers' chats")}: " +
            "each is released in Orca first, or else left alone.";
    }

    private static OrcaView OrcaList(StorageWriteContext c, OrcaHost host, CancellationToken cancel)
    {
        var listing = OrcaWorkers.Read(host.DataDir, host.HandoffDir);
        var cleaner = Cleaner(host);
        var asked = cleaner.Ask();
        var rows = listing.Workers.Select(w =>
        {
            var held = Transcripts(c, w);
            return new OrcaRow(w.Id, w.Name, w.Role, w.Project, w.State, w.Harness, held.Count > 0 ? held.Sum(s => s.Bytes) : null,
                held.Select(s => s.Key).ToList(), w.Workspace, w.RunId);
        }).ToList();
        var worktrees = Worktrees(host, listing)
            .Select(g =>
            {
                cancel.ThrowIfCancellationRequested();
                return new OrcaWorktreeRow(g.First().WorktreeId, g.Key, cleaner.WorktreeBlocked(g.Key, listing.Workers, asked));
            }).ToList();
        return new(rows, OrcaWorkers.DataSizes(host.DataDir, cancel), worktrees, listing.Problem, asked.Off, asked.Report, OrcaToggles.Read(host.DataDir));
    }

    private static StorageApplyView OrcaRemove(StorageWriteContext c, OrcaHost host, OrcaCleanRequest r, IProgress<CoreProgress> progress,
        CancellationToken cancel)
    {
        var listing = OrcaWorkers.Read(host.DataDir, host.HandoffDir);
        if (listing.Problem.Length > 0) throw new StorageException($"Orca data could not be read ({listing.Problem}).");
        var cleaner = Cleaner(host);
        var results = new List<StorageResultItem>();
        foreach (var id in r.Ids)
        {
            if (cancel.IsCancellationRequested) break;
            var worker = listing.Workers.FirstOrDefault(w => w.Id == id);
            if (worker is null)
            {
                results.Add(new(id, id, "skipped", "Orca no longer lists this worker."));
                continue;
            }
            progress.Report(new CoreProgress(results.Count, r.Ids.Count, worker.Name));
            var keys = Transcripts(c, worker).Select(s => s.Key).ToList();
            // unknown: Orca's data does not say which conversation it is, so it is released only. Nothing is guessed
            var unknown = worker.ProviderId.Length == 0;
            var why = keys.Count == 0 && !unknown ? "It has no transcript in the last Scan." : Settle(cleaner, worker);
            if (why.Length > 0)
            {
                results.Add(new(worker.Id, worker.Name, "skipped", why));
                continue;
            }
            if (unknown)
            {
                results.Add(new(worker.Id, worker.Name, "done", "Released. Its transcript is unknown, so nothing was deleted."));
                continue;
            }
            // released just above: the gate is not asked twice
            var deleted = Apply(c, "delete", keys, [], Scanned(c), progress, cancel, released: true).Results;
            var failed = deleted.FirstOrDefault(x => x.Status != "done");
            results.Add(new(worker.Id, worker.Name, failed?.Status ?? "done", failed?.Reason ?? ""));
        }
        return new(results, cancel.IsCancellationRequested);
    }

    private static StorageApplyView OrcaRemoveWorktree(OrcaHost host, OrcaWorktreeRemoveRequest r)
    {
        var listing = OrcaWorkers.Read(host.DataDir, host.HandoffDir);
        if (listing.Problem.Length > 0) throw new StorageException($"Orca data could not be read ({listing.Problem}).");
        // only a worktree Orca itself named: the path never comes from the page
        var worker = listing.Workers.FirstOrDefault(w => w.WorktreeId == r.WorktreeId)
            ?? throw new StorageException("Orca no longer lists this worktree.");
        var cleaner = Cleaner(host);
        var why = cleaner.WorktreeBlocked(worker.Workspace, listing.Workers);
        if (why.Length == 0) why = cleaner.RemoveWorktree(r.WorktreeId);
        return new([new(r.WorktreeId, worker.Workspace, why.Length == 0 ? "done" : "skipped", why)], false);
    }
}
