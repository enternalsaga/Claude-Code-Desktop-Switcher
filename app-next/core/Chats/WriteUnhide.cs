namespace Switcher.Core;

/// <summary>
/// The repair-hidden step (UI-57B): every chat of a profile that Claude Desktop hides for the old link
/// (<see cref="HiddenChats.OldLink"/>) is re-parented where SessionJanus shows it (the placement made since, else the chat the
/// link names; detached: the top level), one row each. The records are read directly, archived ones included. A row's Result
/// is that parent, "" for the top level.
/// </summary>
public sealed partial class ChatPipeline
{
    private const string RepairKind = "repair-hidden", ReparentKind = "reparent";

    private List<BatchRow> PlanRepair(ChatStep step, World world, CancellationToken ct)
    {
        if (world.Profile(step.ProfileId) is not { } profile)
            return [new BatchRow(step.StepId, ReparentKind, "", step.ProfileId ?? "", Skipped, "no-profile")];
        var chats = world.Chats(profile);
        return CodeSessions.List(profile.SessionRoot, ct).Where(s => s.OldLink).Select(s =>
        {
            var parent = chats[s.Id].Parent;
            var row = PlanReparent(step with { Kind = ReparentKind, ChatIds = [s.Id], ParentId = parent }, world)[0] with { Result = parent };
            return row.Status == WouldDo && LoopNote(chats, parent) is { } note ? row with { Reason = note } : row;
        }).ToList();
    }

    // the chat is still put under its parent; which chat of the loop goes under which is for the owner to choose
    private static string? LoopNote(Dictionary<string, SimChat> chats, string parent)
    {
        var up = new List<string>();
        var at = parent;
        for (; chats.ContainsKey(at) && !up.Contains(at, Same); at = chats[at].Parent) up.Add(at);
        var from = up.FindIndex(id => Same.Equals(id, at));
        if (from < 0 || up.Count - from < 2) return null;
        var names = up.Skip(from).Select(id => chats[id].Title).ToList();
        return $"Its parent {string.Join(", ", names.SkipLast(1))} and {names[^1]} name each other as parent: choose which goes under which";
    }

    private List<BatchRow> RunRepair(ChatStep step, List<BatchRow> rows, ChatProfile profile) =>
        rows.GroupBy(r => r.Result!, Same).SelectMany(under =>
        {
            var group = under.ToList();
            try
            {
                var refused = RunReparent(step with { ParentId = under.Key }, group, profile);
                return refused.Count > 0 ? refused : group.Select(r => r with { Status = Done }).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return group.Select(r => r with { Status = Failed, Reason = ex.Message }).ToList();
            }
        }).ToList();
}
