namespace Switcher.Core;

/// <summary>A Claude chat to point at another folder. ProfileId "" is a command-line chat, which cannot be.</summary>
public sealed record RelocateItem(string ProfileId, string ChatId);

/// <summary>Status: done, skipped or failed. WaitFor: the open profiles that alone keep the row from being written (the hook of a
/// Run-when-closed offer). OldFolder: where a done row was, for Undo (UI-56); null when a relocate back would not restore it.</summary>
public sealed record RelocateResult(string ProfileId, string ChatId, string Status, string Reason = "", IReadOnlyList<string>? WaitFor = null,
    string? OldFolder = null);

public sealed partial class ChatPipeline
{
    public const string CliKeepsFolder = "A command-line chat keeps the folder it was started in";

    public const string SameFolderReason = "same-folder";

    /// <summary>
    /// UI-47, UI-56: points chats at another folder that exists. <paramref name="orca"/> says why a CLI session is Orca's to
    /// move, or "". Only the records change (every profile that lists the chat's
    /// CLI session, all or nothing); the transcript, its folder and the earlier transcripts stay where they are, because
    /// "claude --resume" finds a session in any project folder (tried on 2.1.339). A record is written only while its profile is closed.
    /// </summary>
    public IReadOnlyList<RelocateResult> Relocate(IReadOnlyList<RelocateItem> items, string folder, IReadOnlyList<string> cliFolders,
        Func<string, string>? orca = null)
    {
        var all = profiles();
        var idle = new Dictionary<string, IdleResult>(Same);
        IdleResult Idle(ChatProfile p) => idle.TryGetValue(p.Id, out var known) ? known : idle[p.Id] = state.Check(p.Path);
        var there = Path.IsPathFullyQualified(folder) && Directory.Exists(folder);
        return items.Select(item =>
        {
            var row = new RelocateResult(item.ProfileId, item.ChatId, Skipped);
            if (item.ProfileId.Length == 0) return row with { Reason = CliKeepsFolder };
            if (!there) return row with { Reason = "folder-missing" };
            try { return RelocateRecord(row, folder, all, Idle, cliFolders, orca); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"Relocate of {item.ChatId} failed: {ex.Message}");
                return row with { Status = Failed, Reason = ex.Message };
            }
        }).ToList();
    }

    /// <summary>The profiles a relocation of these chats writes to: each row's own and every other that lists its CLI session.</summary>
    public IReadOnlyList<QueueProfile> RelocateProfiles(IReadOnlyList<RelocateItem> items)
    {
        var all = profiles();
        return items.SelectMany(item =>
        {
            var profile = all.FirstOrDefault(p => Same.Equals(p.Id, item.ProfileId));
            return profile is null ? [] : Sharing(all, profile, item.ChatId).Select(s => s.Profile);
        }).DistinctBy(p => p.Id, Same).Select(p => new QueueProfile("claude", p.Id, p.Name)).ToList();
    }

    private sealed record RecordCopy(ChatProfile Profile, string File);

    // the item's own record files, and those of every profile that lists the same CLI session
    private List<RecordCopy> Sharing(IReadOnlyList<ChatProfile> all, ChatProfile profile, string chatId)
    {
        var own = Records(profile.SessionRoot, chatId);
        var found = own.Select(f => new RecordCopy(profile, f)).ToList();
        var cli = own.Count == 0 ? null : ChatHead.Read(own[0])?.FirstValue("cliSessionId");
        if (string.IsNullOrEmpty(cli)) return found;
        foreach (var other in all.Where(p => !Same.Equals(p.Id, profile.Id) && Directory.Exists(p.SessionRoot)))
            foreach (var session in CodeSessions.List(other.SessionRoot, default).Where(s => Same.Equals(ChatHead.Read(s.File)?.FirstValue("cliSessionId"), cli)))
                found.AddRange(Records(other.SessionRoot, session.Id).Select(f => new RecordCopy(other, f)));
        return found;
    }

    private RelocateResult RelocateRecord(RelocateResult row, string folder, IReadOnlyList<ChatProfile> all,
        Func<ChatProfile, IdleResult> idle, IReadOnlyList<string> cliFolders, Func<string, string>? orca)
    {
        var profile = all.FirstOrDefault(p => Same.Equals(p.Id, row.ProfileId));
        if (profile is null) return row with { Reason = "no-profile" };
        var copies = Sharing(all, profile, row.ChatId);
        if (copies.Count == 0) return row with { Reason = "row-gone" };
        var heads = copies.Select(c => (Copy: c, Old: ClaudeImport.FolderOf(ChatHead.Read(c.File)))).ToList();
        var old = heads[0].Old;
        if (string.IsNullOrEmpty(old)) return row with { Reason = "no-folder" };
        if (heads.Any(h => !Same.Equals(h.Old?.TrimEnd('\\'), old.TrimEnd('\\')))) return row with { Reason = "records-differ" };
        if (Same.Equals(old.TrimEnd('\\', '/'), folder.TrimEnd('\\', '/'))) return row with { Reason = SameFolderReason };
        if (orca is not null && copies.Select(c => ChatHead.Read(c.File)?.FirstValue("cliSessionId")).Where(cli => !string.IsNullOrEmpty(cli))
                .Select(cli => orca(cli!)).FirstOrDefault(why => why.Length > 0) is { } held) return row with { Reason = held };

        // what closing a profile does not lift is said first
        var profilesOf = copies.Select(c => c.Profile).DistinctBy(p => p.Id, Same).ToList();
        var checks = profilesOf.Select(p => (Profile: p, Check: idle(p))).ToList();
        if (checks.FirstOrDefault(c => !c.Check.Idle && c.Check.Reason != "running") is { Check: { } unknown }) return row with { Reason = unknown.Reason };
        if (StorageGuard.CliBlockReason(old, cliFolders) is { Length: > 0 } busy) return row with { Reason = busy };
        if (StorageGuard.CliBlockReason(folder, cliFolders) is { Length: > 0 } busyNew) return row with { Reason = busyNew };
        if (copies.Any(c => StorageGuard.IsLocked(c.File))) return row with { Reason = "file-in-use" };
        var open = checks.Where(c => !c.Check.Idle).Select(c => c.Profile.Id).ToList();
        if (open.Count > 0) return row with { Reason = "profile-running", WaitFor = open };

        // a record that says the new folder already would say the old one after a way back
        var named = "\"" + folder.Replace("\\", "\\\\") + "\"";
        var exact = !copies.Any(c => File.ReadAllText(c.File).Contains(named, StringComparison.OrdinalIgnoreCase));

        // one transaction for every record: an error, or a record that does not say the new folder afterwards, takes them all back
        InTransaction("chat-relocate", txn =>
        {
            foreach (var copy in copies) Rewrite(copy.File, text => ClaudeImport.ReplaceFolder(text, old, folder), txn);
            foreach (var copy in copies)
                if (!Same.Equals(ClaudeImport.FolderOf(ChatHead.Read(copy.File))?.TrimEnd('\\'), folder.TrimEnd('\\')))
                    throw new IOException("The chat record does not keep its folder in a form that can be replaced; it was left as it is.");
        });
        return row with { Status = Done, OldFolder = exact ? old : null };
    }
}
