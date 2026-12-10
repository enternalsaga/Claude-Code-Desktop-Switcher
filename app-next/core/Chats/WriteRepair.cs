using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// One item of a repair. Action: recreate-record or none. Status: would-do, done, skipped or failed.
/// </summary>
public sealed record RepairRow(string Id, string Path, string Action, string Status, string Reason = "", string? NewChatId = null);

/// <summary>Refused: "", profile-running or no-account-folder. The rows are in the order of the items.</summary>
public sealed record RepairPlan(string ProfileId, IReadOnlyList<MissingChat> Items, IReadOnlyList<RepairRow> Rows, string Refused = "");

public sealed record RepairResult(IReadOnlyList<RepairRow> Rows, string Refused = "");

/// <summary>
/// chats.repair (Repair-MissingChats, the Claude part): recreates the record of a transcript that no profile lists. The
/// transcript is not touched, nothing is written while the profile runs, and the whole call is one transaction.
/// </summary>
public sealed class ChatRepair(Func<IReadOnlyList<ChatProfile>> profiles, string claudeHome, SafeWriter writer, IProfileState state,
    Action<string>? log = null)
{
    private const string Action = "recreate-record", WouldDo = "would-do", Done = "done", Skipped = "skipped", Failed = "failed";

    // keys of a record that describe the folder of the chat it was made for
    private static readonly string[] FolderKeys = ["gitAnchors", "folderPlace", "shellFolders", "writtenBranches", "workedBranches",
        "sessionPermissionUpdates", "alwaysAllowedReasons"];

    public RepairPlan Plan(string profileId, IReadOnlyList<MissingChat> items, CancellationToken ct = default)
    {
        var (rows, refused, _) = Check(profileId, items, null, ct);
        return new RepairPlan(profileId, items, rows, refused);
    }

    /// <summary>Checks again against what is on disk now; only what the plan said it would do is written.</summary>
    public RepairResult Apply(RepairPlan plan, CancellationToken ct = default)
    {
        var (rows, refused, writes) = Check(plan.ProfileId, plan.Items, plan, ct);
        if (refused.Length > 0 || writes.Count == 0) return new RepairResult(rows, refused);
        var txn = writer.Begin("chat-rebuild");
        try
        {
            foreach (var (_, file, text) in writes) writer.WriteText(file, text, txn);
            writer.Complete(txn);
            foreach (var (at, _, _) in writes) rows[at] = rows[at] with { Status = Done };
        }
        catch (Exception ex)
        {
            var stuck = writer.Undo(txn);
            var message = stuck.Count == 0 ? ex.Message : $"{ex.Message} (could not take back: {string.Join(", ", stuck)})";
            log?.Invoke($"Chat repair failed: {message}");
            foreach (var (at, _, _) in writes) rows[at] = rows[at] with { Status = Failed, Reason = message, NewChatId = null };
        }
        return new RepairResult(rows, refused);
    }

    private (List<RepairRow> Rows, string Refused, List<(int At, string File, string Text)> Writes) Check(string profileId,
        IReadOnlyList<MissingChat> items, RepairPlan? approved, CancellationToken ct)
    {
        var writes = new List<(int, string, string)>();
        RepairRow Skip(MissingChat item, string reason) => new(item.Id, item.Path, "none", Skipped, reason);
        var all = profiles();
        var profile = all.FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (profile is null) return (items.Select(i => Skip(i, "no-profile")).ToList(), "", writes);
        if (!state.Check(profile.Path).Idle) return (items.Select(i => Skip(i, "profile-running")).ToList(), "profile-running", writes);

        var rows = items.Select(i => Skip(i, i.Harness != "claude" ? "unsupported-harness" : i.Reason)).ToList();
        var todo = Enumerable.Range(0, items.Count)
            .Where(n => items[n] is { Harness: "claude", Fixable: true, Reason: "no-record" } &&
                (approved is null || approved.Rows[n].Status == WouldDo)).ToList();
        // a row the plan did not offer keeps what the plan said
        if (approved is not null)
            for (var n = 0; n < rows.Count; n++)
                if (approved.Rows[n].Status != WouldDo) rows[n] = approved.Rows[n];
        if (todo.Count == 0) return (rows, "", writes);

        var store = profile.Store is { } folder ? new DirectoryInfo(folder) : null;
        var templates = store is null ? [] : SafeScan.Files(store, "local_*.json").OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
        if (templates.Length == 0)
        {
            foreach (var n in todo) rows[n] = Skip(items[n], "no-account-folder");
            return (rows, "no-account-folder", writes);
        }

        var listed = new HashSet<string>(MissingChats.ListedIndex(all.Select(p => p.SessionRoot), ct).Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var n in todo)
        {
            ct.ThrowIfCancellationRequested();
            var item = items[n];
            if (!File.Exists(item.Path)) { rows[n] = Skip(item, "transcript-missing"); continue; }
            if (!IsTranscript(item.Path, item.Id)) { rows[n] = Skip(item, "id-mismatch"); continue; }
            // added at once: a second item for the same transcript gets no second record
            if (!listed.Add(item.Id)) { rows[n] = Skip(item, "already-listed"); continue; }
            try
            {
                var facts = Transcript.Facts(item.Path);
                var template = (facts.Cwd is null ? null
                    : templates.FirstOrDefault(f => string.Equals(ChatHead.Read(f.FullName)?.FirstValue("cwd"), facts.Cwd, StringComparison.OrdinalIgnoreCase)))
                    ?? templates[0];
                var sameFolder = string.Equals(ChatHead.Read(template.FullName)?.FirstValue("cwd") ?? "", facts.Cwd, StringComparison.OrdinalIgnoreCase);
                var chatId = approved?.Rows[n].NewChatId ?? "local_" + Guid.NewGuid();
                var text = ChatTranscripts.MergedRecord(Read(template.FullName), chatId, item.Id, facts.Title,
                    new DateTimeOffset(File.GetLastWriteTimeUtc(item.Path)).ToUnixTimeMilliseconds(),
                    facts.Cwd, facts.CreatedAt, facts.Cwd is not null && !sameFolder ? FolderKeys : null);
                writes.Add((n, Path.Combine(store!.FullName, chatId + ".json"), text));
                rows[n] = new RepairRow(item.Id, item.Path, Action, WouldDo, NewChatId: chatId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                rows[n] = new RepairRow(item.Id, item.Path, Action, Failed, ex.Message);
            }
        }
        return (rows, "", writes);
    }

    // the path of an item is not trusted: it must be <claudeHome>\projects\<one folder>\<id>.jsonl, the id being a GUID
    private bool IsTranscript(string path, string id)
    {
        if (!Regex.IsMatch(id, @"\A[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\z")) return false;
        try
        {
            var full = Path.GetFullPath(path);
            return Path.GetExtension(full).Equals(".jsonl", StringComparison.OrdinalIgnoreCase) &&
                   Path.GetFileNameWithoutExtension(full).Equals(id, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(full)),
                       Path.GetFullPath(Path.Combine(claudeHome, "projects")).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    private static string Read(string path)
    {
        using var reader = new StreamReader(new MemoryStream(ChatReader.ReadShared(path)), new System.Text.UTF8Encoding(false), true);
        return reader.ReadToEnd();
    }
}
