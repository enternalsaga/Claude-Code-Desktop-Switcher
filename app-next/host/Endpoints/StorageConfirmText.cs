using System.Globalization;
using Switcher.Core;

namespace Switcher;

/// <summary>The words of the confirmations (Get-StorageConfirmContent), shared by Storage and the chat list.</summary>
public static partial class StorageWriteEndpoints
{
    internal static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
        < 1024 * 1024 * 1024 => (bytes / 1048576.0).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
        _ => (bytes / 1073741824.0).ToString("0.#", CultureInfo.InvariantCulture) + " GB",
    };

    private static string Count(IReadOnlyList<StorageSession> s) => $"{s.Count} session{(s.Count == 1 ? "" : "s")} ({Size(s.Sum(x => x.Bytes))})";

    // Trim, Summarize and Clear act on the current transcript only
    private static string EarlierStay(IReadOnlyList<StorageSession> sessions) =>
        sessions.Count(s => s.Parts.Any(p => p.Role.StartsWith("prior-", StringComparison.Ordinal))) is > 0 and var n
            ? $"\n\n{n} chat{(n == 1 ? " has" : "s have")} earlier transcripts from being resumed: they are left as they are."
            : "";

    private static (string Title, string Ok, string Text) ConfirmClear(List<StorageSession> sessions, List<ClearPreview> rows)
    {
        var text = $"Clear {rows.Count} chat{(rows.Count == 1 ? "" : "s")}: their history goes to the Recycle Bin; the chats stay in the list, empty. " +
                   $"Frees {Size(rows.Where(p => !p.FreesNoSpace).Sum(p => p.Bytes))}.";
        if (rows.Count(p => p.FreesNoSpace && !p.CacheOnly) is > 0 and var none)
            text += $"\n\n{none} of them free{(none == 1 ? "s" : "")} no space: Codex resets such a chat itself and keeps its old files, " +
                    "so nothing of it goes to the Recycle Bin.";
        if (rows.Count(p => p.CacheOnly) is > 0 and var cacheOnly)
            text += $"\n\n{cacheOnly} of them exist{(cacheOnly == 1 ? "s" : "")} only in Codex's cache: their history is deleted for good, " +
                    "nothing goes to the Recycle Bin.";
        text += "\n\nNo archive is made: it cannot be undone from the Archived view, only from the Recycle Bin.";
        // a chat whose files Clear edits itself loses its rows of the history cache, which no Recycle Bin gets
        if (sessions.Zip(rows).Any(c => c.First.Harness == "codex" && !c.Second.FreesNoSpace))
            text += " Codex's cached copy of their history is deleted for good.";
        if (sessions.Any(s => s.Harness == "claude"))
            text += "\n\nClose any Claude Code terminal still working in these folders first; it cannot be detected.";
        if (sessions.Any(s => s.Profiles.Count > 1))
            text += $"\n\nProfiles affected: {string.Join(", ", ProfileNames(sessions))}. A chat shared by several profiles is emptied in all of them.";
        return ("Clear chats", "Clear", text + EarlierStay(sessions));
    }

    // UI-43: what running the waiting rows later does, as the user is not asked again
    private static string WaitText(string action, int n, ArchiveTargetSetting? target)
    {
        var what = action switch
        {
            "delete" => "deleted; they can be recovered from the Recycle Bin, and a chat with paths too long for it is quarantined " +
                        "and permanently deleted after 14 days unless restored",
            "clear" => "cleared; their history goes to the Recycle Bin and no archive is made",
            "archive" => $"archived to {(target is { Kind: "local" } ? target.Path : "Google Drive")}, checked, then removed",
            "trim" => "trimmed, after a full archive of each",
            _ => "summarized: the redacted transcript is sent to Anthropic or OpenAI with your sign-in and uses tokens",
        };
        return $"{n} can run when the app is closed: {(n == 1 ? "it is" : "they are")} then {what}. " +
               "That includes chats used in the last 30 minutes; one with new messages by then is left alone.";
    }

    private const string BinSentence = "Recoverable from the Recycle Bin until it is emptied. If Windows would delete a file for good " +
        "instead (a drive without a Recycle Bin, or a file too large for it), that session is refused and nothing is deleted.";

    internal const string QuarantineNote = "Quarantine (purged after 14 days)";

    // UI-48: the confirmation says which rows do not go to the Recycle Bin
    private static string QuarantineText(string text, List<StorageSession> rows, int all)
    {
        var named = string.Join('\n', rows.Take(8).Select(s => "- " + s.Title)) + (rows.Count > 8 ? $"\n- and {rows.Count - 8} more" : "");
        var which = rows.Count == all ? (all == 1 ? "This chat has" : "These chats have") : $"{rows.Count} of them {(rows.Count == 1 ? "has" : "have")}";
        // nothing of this run reaches the bin, so it must not say it does
        if (rows.Count == all) text = text.Replace("\n\n" + BinSentence, "");
        return $"{text}\n\n{which} paths too long for the Recycle Bin: {QuarantineNote}, not the Recycle Bin.\n{named}\n\n" +
               "Items are permanently deleted after 14 days unless restored.";
    }

    private static string LeftOut(IReadOnlyList<StorageBlockedItem> blocked) =>
        "Left out:\n" + string.Join('\n', blocked.Take(8).Select(b => $"- {b.Title}: {b.Reason}")) +
        (blocked.Count > 8 ? $"\n- and {blocked.Count - 8} more" : "");

    private static List<string> ProfileNames(IReadOnlyList<StorageSession> sessions) =>
        sessions.SelectMany(s => s.Profiles).Select(p => p.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();

    // Get-StorageConfirmContent
    private static (string Title, string Ok, string Text) Confirm(StorageWriteContext c, string action, List<StorageSession> rows,
        IReadOnlyList<string> tools, ArchiveTargetSetting? target)
    {
        var n = Count(rows);
        var names = ProfileNames(rows);
        var profiles = names.Count > 0
            ? $"Profiles affected: {string.Join(", ", names)}. A session shared by several profiles disappears from all of them."
            : "No profile is affected (CLI sessions only).";
        var where = target is null ? "the archive" : target.Kind == "drive" ? "Google Drive (encrypted)" : target.Path;
        string title, ok, text;
        switch (action)
        {
            case "archive":
                (title, ok) = ("Archive sessions", "Archive");
                text = $"Archive {n} to {where}?\n\n{profiles}\n\nEach session is zipped, checked, and copied to the archive. Only after the copy is " +
                       "verified is it removed from the app, and the original is then deleted for good. You can bring it back from the Archived view.";
                break;
            case "delete":
                (title, ok) = ("Delete sessions", "Delete");
                text = $"Delete {n}?\n\n{profiles}\n\n{BinSentence}";
                break;
            case "trim":
                (title, ok) = ("Trim sessions", "Trim");
                var inPlace = rows.Count(InPlace);
                var mode = inPlace == rows.Count ? "InPlace" : inPlace == 0 ? "ReadOnlyCopy"
                    : $"InPlace for {inPlace}, ReadOnlyCopy for {rows.Count - inPlace} (sub-agents and harnesses that cannot be cut in place)";
                text = $"Trim the large tool outputs of {n}?\n\n{profiles}\n\nA full archive is made first, so the cut text can be brought back. Mode: {mode}.";
                break;
            default:
                (title, ok) = ("Summarize sessions", "Summarize");
                var plan = new StorageSummarizer(c.Machine(), c.WorkDir, tools, c.Summarize).Plan(rows);
                var used = plan.Select(p => p.Tool).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();
                var providers = used.Select(t => t == "claude" ? "Anthropic" : t == "codex" ? "OpenAI" : t);
                text = $"Summarize {n} with {string.Join(", ", used)}?\n\nAbout {plan.Sum(p => p.EstTokens).ToString("N0", CultureInfo.InvariantCulture)} " +
                       $"input tokens in total.\n\nThis sends the redacted transcript to {string.Join(", ", providers)} using your " +
                       $"{string.Join(", ", used)} sign-in and uses tokens. A full archive is made first.";
                break;
        }
        if (action is "archive" or "delete" && rows.Any(s => s.Harness == "claude"))
            text += "\n\nClose any Claude Code terminal still working in these folders first; it cannot be detected.";
        // UI-42B: the app's own list is not rewritten
        if (action == "archive" && rows.Any(s => s.Harness == "antigravity"))
            text += "\n\nAntigravity keeps listing an archived chat as \"Conversation unavailable\" until it is restored.";
        if (action is "trim" or "summarize") text += EarlierStay(rows);
        return (title, ok, text);
    }
}
