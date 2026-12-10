namespace Switcher.Core;

// "Merge into the newer" (Get-ChatMergePlan): the newest chat is kept, the others are archived, and no transcript is written.
public sealed partial class ChatPipeline
{
    private const string Newer = "newer";
    private const string StaysWhereItIs = "The chat above it was not archived, so it stays where it is.";

    // a chat that moves, and the archived chat above it that makes it move
    private sealed record NewerMove(string ChatId, string ParentId, string After);

    private List<BatchRow> PlanNewer(ChatStep step, World world)
    {
        var profile = world.Profile(step.ProfileId);
        var ids = step.ChatIds.Distinct(Same).ToList();
        BatchRow Row(string id, string status, string reason = "") => new(step.StepId, step.Kind, id, profile?.Id ?? "", status, reason);
        List<BatchRow> All(string reason) => ids.Select(id => Row(id, Skipped, reason)).ToList();

        if (profile is null) return All("no-profile");
        if (ids.Count < 2) return All("merge-incomplete");
        if (string.IsNullOrEmpty(archiveFolder)) return All("needs-archive-target");

        var chats = world.Chats(profile);
        var problems = ids.Select(id =>
            !chats.TryGetValue(id, out var chat) ? Row(id, Skipped, "row-gone")
            : chat.Consumed ? Row(id, Superseded, chat.Why)
            : Row(id, WouldDo)).ToList();
        if (problems.Any(r => r.Status != WouldDo))
            return problems.Select(r => r.Status == WouldDo ? r with { Status = Skipped, Reason = "merge-incomplete" } : r).ToList();

        var chosen = ids.Select(id => chats[id]).OrderByDescending(c => c.Activity).ThenByDescending(c => c.Updated).ToList();
        var keep = chosen[0];
        var older = chosen.Skip(1).Select(c => c.Id).ToHashSet(Same);
        var moves = NewerMoves(world, chats, keep.Id, older);

        var rows = ids.Select(id => Row(id, WouldDo) with { Result = keep.Id }).ToList();
        rows.AddRange(moves.Select(m => new BatchRow(step.StepId, "reattach", m.ChatId, profile.Id, WouldDo, Result: keep.Id)));

        foreach (var id in older) (chats[id].Consumed, chats[id].Why) = (true, "merged");
        foreach (var move in moves) chats[move.ChatId].Parent = move.ParentId;
        return rows;
    }

    // a child of an older chat goes under the kept one; a kept chat below an older one takes the top-most older one's place
    private static List<NewerMove> NewerMoves(World world, Dictionary<string, SimChat> chats, string keep, HashSet<string> older)
    {
        var moves = chats.Values.Where(c => !c.Consumed && !Same.Equals(c.Id, keep) && !older.Contains(c.Id) && older.Contains(c.Parent))
            .Select(c => new NewerMove(c.Id, keep, c.Parent)).ToList();
        if (world.Above(chats, keep).LastOrDefault(older.Contains) is { } top)
            moves.Add(new NewerMove(keep, chats.ContainsKey(chats[top].Parent) ? chats[top].Parent : "", top));
        return moves;
    }

    private List<BatchRow> RunNewer(ChatStep step, List<BatchRow> rows, ChatProfile profile, IReadOnlyList<ChatProfile> all, CancellationToken ct)
    {
        var merged = rows.Where(r => r.Kind == "merge").ToList();
        if (merged.Count != step.ChatIds.Distinct(Same).Count()) return rows.Select(r => r with { Status = Skipped, Reason = "merge-incomplete" }).ToList();
        var keep = merged[0].Result!;
        var older = merged.Select(r => r.ChatId).Where(id => !Same.Equals(id, keep)).ToHashSet(Same);

        // the tree as it is before anything is archived
        var world = new World([profile], ct);
        var moves = NewerMoves(world, world.Chats(profile), keep, older);

        var users = Transcripts(all, profile.Id, older, ct);
        var done = merged.Select(r => older.Contains(r.ChatId) ? ArchiveOne(profile, r, users) : r with { Status = Done }).ToList();
        var gone = done.Where(r => r.Status == Done && older.Contains(r.ChatId)).Select(r => r.ChatId).ToHashSet(Same);

        foreach (var row in rows.Where(r => r.Kind == "reattach"))
        {
            var move = moves.FirstOrDefault(m => Same.Equals(m.ChatId, row.ChatId));
            if (move is null) { done.Add(row with { Status = Skipped, Reason = "not-in-plan" }); continue; }
            // only when the chat above it really went to the archive
            if (!gone.Contains(move.After)) { done.Add(row with { Status = Skipped, Reason = StaysWhereItIs }); continue; }
            try
            {
                InTransaction("chat-parent", txn => SetParent(profile, move.ChatId, move.ParentId, txn));
                done.Add(row with { Status = Done });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { done.Add(row with { Status = Failed, Reason = ex.Message }); }
        }
        return done;
    }
}
