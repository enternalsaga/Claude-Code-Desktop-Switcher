namespace Switcher.Core;

/// <summary>
/// One staged drag. Kind is move, reparent, merge, archive or transfer (chats of <paramref name="SourceHarness"/> into the
/// profile <paramref name="TargetProfileId"/> of <paramref name="TargetHarness"/>; no target harness = handoff file only). A move copies the chats (from <paramref name="ProfileId"/>, or from where
/// they are newest) into <paramref name="TargetProfileId"/>, under <paramref name="TargetParentId"/> when given. A reparent sets
/// <paramref name="ParentId"/> (null or "" = top level). A merge joins the chats of <paramref name="ProfileId"/>, oldest first;
/// with Mode "newer" it keeps the newest and archives the others (Title and ParentId are not used). An archive step archives
/// the chats of <paramref name="ProfileId"/>. A repair-hidden step names no chats: the plan finds those of
/// <paramref name="ProfileId"/> that the old parent link hides, and its rows are re-parents.
/// </summary>
public sealed record ChatStep(string StepId, string Kind, IReadOnlyList<string> ChatIds, string? ProfileId = null,
    string? TargetProfileId = null, string? TargetParentId = null, string? ParentId = null, string? Mode = null, string? Title = null,
    string? SourceHarness = null, string? TargetHarness = null);

/// <summary>
/// One step and chat. Kind is the step's, or "reattach" for a child that follows a merge. Status: would-do, done, skipped,
/// superseded, failed or not-run. Result is the new chat of a merge, or what a move did (copied, updated, renamed). A transfer
/// row plans its mode in Result and, once applied, carries what happened in <paramref name="Transfer"/>. <paramref name="Bytes"/>:
/// in a move that copies or updates the record, the size of the record it reads from the source profile (the transcript is shared,
/// not copied); 0 elsewhere.
/// </summary>
public sealed record BatchRow(string StepId, string Kind, string ChatId, string ProfileId, string Status, string Reason = "",
    string? Result = null, TransferResult? Transfer = null, long Bytes = 0);

/// <summary><paramref name="WillRestart"/>: the ids of the profiles Apply closes first and opens again afterwards.</summary>
public sealed record BatchPlan(IReadOnlyList<ChatStep> Steps, IReadOnlyList<BatchRow> Rows, IReadOnlyList<string> WillRestart);

public sealed record BatchResult(IReadOnlyList<BatchRow> Rows, IReadOnlyList<string> Restarted, IReadOnlyList<string> NotReopened);

/// <summary>A profile as the chat writes see it. <paramref name="Store"/> is the account\org folder new records go into.</summary>
public sealed record ChatProfile(string Id, string Name, string Path, string SessionRoot, string? Store)
{
    public static List<ChatProfile> From(ProfilesList list, ProfilePaths paths) => list.Get(skipStatus: true)
        .Select(p => new ChatProfile(p.Id, p.Name, p.Path, paths.CodeSessionRoot(p.Path, p.IsDefault), paths.CodeSessionStore(p.Path, p.IsDefault)))
        .ToList();
}

/// <summary>
/// The staged chat writes: a plan simulates the steps in order and writes nothing; apply plans again on what is on disk now,
/// closes the running profiles it must write to, runs the steps (one transaction each) and opens those profiles again.
/// <paramref name="archiveFolder"/> is the local Storage archive that merged originals go to; null when none is set.
/// </summary>
public sealed partial class ChatPipeline(Func<IReadOnlyList<ChatProfile>> profiles, string claudeHome, SafeWriter writer,
    IProfileState state, IProfileLauncher launcher, string? archiveFolder, Action<string>? log = null, TransferService? transfer = null)
{
    private const string WouldDo = "would-do", Done = "done", Skipped = "skipped", Superseded = "superseded", Failed = "failed", NotRun = "not-run";
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    public Task<BatchPlan> BatchPlanAsync(IReadOnlyList<ChatStep> steps, CancellationToken ct = default) =>
        Task.Run(() => Plan(steps, null, ct), ct);

    private BatchPlan Plan(IReadOnlyList<ChatStep> steps, BatchPlan? approved, CancellationToken ct)
    {
        var world = new World(profiles(), ct);
        var rows = new List<BatchRow>();
        foreach (var step in steps)
        {
            ct.ThrowIfCancellationRequested();
            // the new chat of a merge keeps the id the approved plan gave it, so that later steps still name it
            var newId = approved?.Rows.FirstOrDefault(r => r.StepId == step.StepId && r.Kind == "merge" && r.Result is not null)?.Result;
            rows.AddRange(step.Kind switch
            {
                "move" => PlanMove(step, world),
                "reparent" => PlanReparent(step, world),
                RepairKind => PlanRepair(step, world, ct),
                "merge" => PlanMerge(step, world, newId),
                "archive" => PlanArchive(step, world),
                TransferKind => PlanTransfer(step, world),
                _ => step.ChatIds.Select(id => new BatchRow(step.StepId, step.Kind, id, "", Skipped, "unknown-step")).ToList(),
            });
        }

        var restart = new List<string>();
        foreach (var id in rows.Where(r => r.Status == WouldDo && r.Kind != TransferKind).Select(r => r.ProfileId).Distinct(Same).ToList())
        {
            var idle = state.Check(world.Profile(id)!.Path);
            if (idle.Idle) continue;
            if (idle.Reason == "running") restart.Add(id);
            else rows = rows.Select(r => Same.Equals(r.ProfileId, id) && r.Status == WouldDo ? r with { Status = Skipped, Reason = idle.Reason } : r).ToList();
        }
        return new BatchPlan(steps, rows, restart);
    }

    public Task<BatchResult> BatchApplyAsync(BatchPlan plan, IProgress<CoreProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => ApplyAsync(plan, progress, ct), ct);

    private async Task<BatchResult> ApplyAsync(BatchPlan plan, IProgress<CoreProgress>? progress, CancellationToken ct)
    {
        var now = Plan(plan.Steps, plan, ct);
        var rows = Merged(plan, now);
        var closed = new List<ChatProfile>();
        var restarted = new List<string>();
        var notReopened = new List<string>();
        var all = profiles();
        try
        {
            var touched = rows.Where(r => r.Status == WouldDo).Select(r => r.ProfileId).ToHashSet(Same);
            // only what the plan said it would close: one opened since then is left alone and its rows are skipped
            foreach (var profile in all.Where(p => touched.Contains(p.Id) && plan.WillRestart.Contains(p.Id, Same) && now.WillRestart.Contains(p.Id, Same)))
            {
                progress?.Report(new CoreProgress(0, plan.Steps.Count, $"Closing {profile.Name}…"));
                var stopped = await state.StopAsync(profile.Path, ct).ConfigureAwait(false);
                if (!stopped)
                {
                    // nothing is written while one of them stays open
                    rows = rows.Select(r => r.Status == WouldDo ? r with { Status = Skipped, Reason = "did-not-quit" } : r).ToList();
                    break;
                }
                closed.Add(profile);
            }
            rows = RunSteps(plan.Steps, rows, all, progress, ct);
        }
        finally
        {
            // whatever happened, what this batch closed is opened again, once each
            foreach (var profile in closed)
            {
                var launch = await launcher.LaunchAsync(profile.Id, CancellationToken.None).ConfigureAwait(false);
                if (launch.Status == "failed") notReopened.Add(profile.Id);
                else restarted.Add(profile.Id);
            }
        }
        return new BatchResult(rows, restarted, notReopened);
    }

    // a row is done only when the plan the user saw and the disk as it is now both say would-do
    private static List<BatchRow> Merged(BatchPlan approved, BatchPlan now)
    {
        static (string, string, string) Key(BatchRow r) => (r.StepId, r.Kind, r.ChatId.ToLowerInvariant());
        var fresh = now.Rows.GroupBy(Key).ToDictionary(g => g.Key, g => g.First());
        return approved.Rows.Select(row =>
        {
            if (row.Status != WouldDo) return row;
            if (!fresh.TryGetValue(Key(row), out var current)) return row with { Status = Skipped, Reason = "row-gone" };
            if (current.Status != WouldDo) return current;
            // another chat would be kept than the one the user saw
            if (approved.Steps.Any(s => s.StepId == row.StepId && s.Mode == Newer) && !Same.Equals(current.Result, row.Result)) return row with { Status = Skipped, Reason = "not-in-plan" };
            return Same.Equals(current.ProfileId, row.ProfileId) ? current : row with { Status = Skipped, Reason = "not-in-plan" };
        }).ToList();
    }

    private List<BatchRow> RunSteps(IReadOnlyList<ChatStep> steps, List<BatchRow> rows, IReadOnlyList<ChatProfile> all,
        IProgress<CoreProgress>? progress, CancellationToken ct)
    {
        var broken = false;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var mine = rows.Where(r => r.StepId == step.StepId && r.Status == WouldDo).ToList();
            if (mine.Count == 0) continue;
            if (broken || ct.IsCancellationRequested)
            {
                rows = Replace(rows, mine, r => r with { Status = NotRun });
                continue;
            }
            progress?.Report(new CoreProgress(i, steps.Count, $"Step {i + 1} of {steps.Count}: {step.Kind}…"));
            if (step.Kind == TransferKind)
            {
                rows = Replace(rows, mine, r => RunTransfer(step, r, ct));
                continue;
            }
            var profile = all.First(p => Same.Equals(p.Id, mine[0].ProfileId));
            if (!state.Check(profile.Path).Idle)
            {
                rows = Replace(rows, mine, r => r with { Status = Skipped, Reason = "profile-running" });
                continue;
            }
            try
            {
                var result = step.Kind switch
                {
                    "move" => RunMove(step, mine, profile, all),
                    "reparent" => RunReparent(step, mine, profile),
                    RepairKind => RunRepair(step, mine, profile),
                    "archive" => RunArchive(mine, profile, all, ct),
                    "merge" when step.Mode == Newer => RunNewer(step, mine, profile, all, ct),
                    _ => RunMerge(step, mine, profile, all, ct),
                };
                rows = Replace(rows, mine, r => result.FirstOrDefault(x => x.Kind == r.Kind && Same.Equals(x.ChatId, r.ChatId)) ?? r with { Status = Done });
                // a chat that could not be archived stops the batch, as a failed step does
                if ((step.Kind == "archive" || step.Mode == Newer) && result.Any(x => x.Status == Failed && x.Kind != "reattach")) broken = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log?.Invoke($"Chat step {step.Kind} failed: {ex.Message}");
                rows = Replace(rows, mine, r => r with { Status = Failed, Reason = ex.Message });
                broken = true;
            }
        }
        return rows;
    }

    private static List<BatchRow> Replace(List<BatchRow> rows, List<BatchRow> some, Func<BatchRow, BatchRow> change)
    {
        var set = new HashSet<BatchRow>(some, ReferenceEqualityComparer.Instance);
        return rows.Select(r => set.Contains(r) ? change(r) : r).ToList();
    }

    /// <summary>Runs the writes of one step as one transaction: an error takes them all back and is passed on.</summary>
    private void InTransaction(string op, Action<WriteTxn> writes)
    {
        var txn = writer.Begin(op);
        try
        {
            writes(txn);
            writer.Complete(txn);
        }
        catch (Exception ex)
        {
            var stuck = writer.Undo(txn);
            if (stuck.Count == 0) throw;
            throw new IOException($"{ex.Message} (could not take back: {string.Join(", ", stuck)})", ex);
        }
    }
}
