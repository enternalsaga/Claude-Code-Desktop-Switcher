namespace Switcher.Core;

// The archive step (Invoke-ChatArchive): each chat stands alone, so one that cannot be archived leaves the others be.
public sealed partial class ChatPipeline
{
    private List<BatchRow> PlanArchive(ChatStep step, World world)
    {
        var profile = world.Profile(step.ProfileId);
        var ids = step.ChatIds.Distinct(Same).ToList();
        BatchRow Row(string id, string status, string reason = "") => new(step.StepId, step.Kind, id, profile?.Id ?? "", status, reason);

        if (profile is null) return ids.Select(id => Row(id, Skipped, "no-profile")).ToList();
        if (string.IsNullOrEmpty(archiveFolder)) return ids.Select(id => Row(id, Skipped, "needs-archive-target")).ToList();

        var chats = world.Chats(profile);
        return ids.Select(id =>
        {
            if (!chats.TryGetValue(id, out var chat)) return Row(id, Skipped, "row-gone");
            if (chat.Consumed) return Row(id, Superseded, chat.Why);
            // its children are left as they are: they show at the top level
            (chat.Consumed, chat.Why) = (true, "archived");
            return Row(id, WouldDo);
        }).ToList();
    }

    private List<BatchRow> RunArchive(List<BatchRow> rows, ChatProfile profile, IReadOnlyList<ChatProfile> all, CancellationToken ct)
    {
        var users = Transcripts(all, profile.Id, rows.Select(r => r.ChatId).ToHashSet(Same), ct);
        return rows.Select(row => ArchiveOne(profile, row, users)).ToList();
    }

    /// <summary>Done only when the archive was written and the profile has no record of the chat left.</summary>
    private BatchRow ArchiveOne(ChatProfile profile, BatchRow row, HashSet<string> users)
    {
        try
        {
            Archive(profile, row.ChatId, users);
            return Records(profile.SessionRoot, row.ChatId).Count == 0
                ? row with { Status = Done }
                : row with { Status = Failed, Reason = "It changed while it was being archived, so it is still listed." };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log?.Invoke($"Archiving {row.ChatId} failed: {ex.Message}");
            return row with { Status = Failed, Reason = ex.Message };
        }
    }
}
