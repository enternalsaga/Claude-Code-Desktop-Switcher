namespace Switcher.Core;

/// <summary>
/// The "transfer" step: chats of one app's profile into another app's. The source stays as it is, no running Claude profile is
/// closed for it, and each chat stands alone: one that fails or has to wait does not stop the batch.
/// </summary>
public sealed partial class ChatPipeline
{
    private const string TransferKind = "transfer";

    private static TransferProfile? TargetOf(ChatStep step) =>
        step.TargetHarness is { Length: > 0 } harness ? new TransferProfile(harness, step.TargetProfileId ?? "", "") : null;

    private List<BatchRow> PlanTransfer(ChatStep step, World world)
    {
        var target = TargetOf(step);
        BatchRow Row(string id, string status, string reason = "", string? result = null) =>
            new(step.StepId, step.Kind, id, target?.Id ?? "", status, reason, result);
        if (transfer is null) return step.ChatIds.Select(id => Row(id, Skipped, "unknown-step")).ToList();

        var source = step.SourceHarness ?? "claude";
        string mode;
        bool blocked;
        try
        {
            mode = transfer.Mode(source, target?.Harness);
            blocked = transfer.Blocked(target, mode);
        }
        catch (ArgumentException ex) { return step.ChatIds.Select(id => Row(id, Skipped, ex.Message)).ToList(); }

        // only Claude's chats are known to the plan; another app's are looked for when it is applied
        var claude = Same.Equals(source, "claude");
        var profile = claude ? world.Profile(step.ProfileId) : null;
        return step.ChatIds.Select(id =>
        {
            if (claude && profile is null) return Row(id, Skipped, "no-profile");
            if (profile is not null)
            {
                if (!world.Chats(profile).TryGetValue(id, out var chat)) return Row(id, Skipped, "row-gone");
                if (chat.Consumed) return Row(id, Superseded, chat.Why);
            }
            return blocked ? Row(id, Skipped, "close-first") : Row(id, WouldDo, result: mode);
        }).ToList();
    }

    private BatchRow RunTransfer(ChatStep step, BatchRow row, CancellationToken ct)
    {
        try
        {
            var result = transfer!.Transfer(step.SourceHarness ?? "claude", step.ProfileId ?? "", row.ChatId, TargetOf(step), ct);
            var done = row with { Transfer = result };
            return result.Status switch
            {
                "failed" => done with { Status = Failed, Reason = result.Reason },
                "skipped" => done with { Status = Skipped, Reason = result.Reason },
                "close-first" or "needs-root" or "kind-mismatch" or "no-native" => done with { Status = Skipped, Reason = result.Status },
                _ => done with { Status = Done, Result = result.Status },
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.Invoke($"Chat transfer failed: {ex.Message}");
            return row with { Status = Failed, Reason = ex.Message };
        }
    }
}
