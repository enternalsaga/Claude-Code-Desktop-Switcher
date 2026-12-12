using System.Text;

namespace Switcher.Core;

public sealed partial class ChatPipeline
{
    // the chats a merge in this batch has made; their transcript is not there yet when a later step is planned
    private const string Planned = "planned:";

    private List<BatchRow> PlanMerge(ChatStep step, World world, string? newId)
    {
        var profile = world.Profile(step.ProfileId);
        var ids = step.ChatIds.Distinct(Same).ToList();
        BatchRow Row(string id, string status, string reason = "") => new(step.StepId, step.Kind, id, profile?.Id ?? "", status, reason);
        List<BatchRow> All(string reason) => ids.Select(id => Row(id, Skipped, reason)).ToList();

        if (profile is null) return All("no-profile");
        if (step.Mode == Newer) return PlanNewer(step, world);
        if (step.Mode is { Length: > 0 } mode && mode != "append") return All("summary-unavailable");
        if (ids.Count < 2) return All("need-two-chats");
        if (string.IsNullOrEmpty(archiveFolder)) return All("needs-archive-target");

        var chats = world.Chats(profile);
        var working = WorkingSessions.Find(profile.SessionRoot).Select(w => w.Id).ToHashSet(Same);
        var problems = ids.Select(id =>
            !chats.TryGetValue(id, out var chat) ? Row(id, Skipped, "row-gone")
            : chat.Consumed ? Row(id, Superseded, chat.Why)
            : !chat.Cli.StartsWith(Planned, StringComparison.Ordinal) && Transcript(chat.Cli) is null ? Row(id, Skipped, "no-transcript")
            : working.Contains(id) ? Row(id, Skipped, "working")
            : Row(id, WouldDo)).ToList();
        // a merge takes all of its chats or none
        if (problems.Any(r => r.Status != WouldDo))
            return problems.Select(r => r.Status == WouldDo ? r with { Status = Skipped, Reason = "merge-incomplete" } : r).ToList();

        newId ??= "local_" + Guid.NewGuid();
        var newest = chats[ids[^1]];
        var parent = step.ParentId ?? world.Above(chats, newest.Id).FirstOrDefault(a => !ids.Contains(a, Same)) ?? "";
        // a child that is also above the new chat stays where it is: under the new chat it would make a loop
        var above = parent.Length == 0 ? new HashSet<string>(Same) : world.Above(chats, parent).Append(parent).ToHashSet(Same);
        var children = chats.Values.Where(c => !c.Consumed && ids.Contains(c.Parent, Same) && !ids.Contains(c.Id, Same) && !above.Contains(c.Id)).ToList();

        var rows = ids.Select(id => Row(id, WouldDo) with { Result = newId }).ToList();
        rows.AddRange(children.Select(c => new BatchRow(step.StepId, "reattach", c.Id, profile.Id, WouldDo, Result: newId)));

        foreach (var id in ids) chats[id].Consumed = true;
        foreach (var child in children) child.Parent = newId;
        chats[newId] = new SimChat
        {
            Id = newId, Title = Title(step, newest), Parent = parent, Cli = Planned + newId,
            Activity = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        return rows;
    }

    private static string Title(ChatStep step, SimChat newest) => step.Title is { Length: > 0 } t ? t : $"{newest.Title} (merged)";

    // the newest transcript of a CLI session over every project folder
    private string? Transcript(string cli)
    {
        var projects = Path.Combine(claudeHome, "projects");
        if (cli.Length == 0 || cli.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !Directory.Exists(projects)) return null;
        return Folders(projects).Select(d => Path.Combine(d, cli + ".jsonl")).Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    private sealed record MergeSource(string ChatId, string Record, string Transcript, ChatHead? Head);

    private MergeSource ReadSource(ChatProfile profile, string id)
    {
        var record = Records(profile.SessionRoot, id).FirstOrDefault() ?? throw new IOException($"{id} has no record any more.");
        var head = ChatHead.Read(record);
        var transcript = Transcript(head?.FirstValue("cliSessionId") ?? "")
            ?? throw new IOException($"'{head?.FirstValue("title") ?? id}' has no transcript on this computer.");
        return new MergeSource(id, record, transcript, head);
    }

    private List<BatchRow> RunMerge(ChatStep step, List<BatchRow> rows, ChatProfile profile, IReadOnlyList<ChatProfile> all, CancellationToken ct)
    {
        var merged = rows.Where(r => r.Kind == "merge").ToList();
        if (merged.Count != step.ChatIds.Distinct(Same).Count()) return rows.Select(r => r with { Status = Skipped, Reason = "merge-incomplete" }).ToList();
        var newId = merged[0].Result!;
        var sources = merged.Select(r => ReadSource(profile, r.ChatId)).ToList();
        var newest = sources[^1];
        foreach (var source in sources.Where(s => InUse(s.Record) || InUse(s.Transcript)))
            throw new IOException($"'{source.Head?.FirstValue("title") ?? source.ChatId}' cannot be archived now, so nothing was merged.");

        var session = Guid.NewGuid().ToString();
        var lines = ChatTranscripts.Join(sources.Select(s => (IReadOnlyList<ChatLine>)ChatTranscripts.Read(ChatTranscripts.Lines(s.Transcript))).ToList(), session);
        var problems = ChatTranscripts.Problems(lines, session);
        if (problems.Count > 0) throw new IOException($"The merged transcript did not pass the check, so nothing was changed: {string.Join(", ", problems)}.");

        var title = step.Title is { Length: > 0 } t ? t : $"{newest.Head?.FirstValue("title") ?? newest.ChatId} (merged)";
        var record = ChatTranscripts.MergedRecord(Encoding.UTF8.GetString(ChatReader.ReadShared(newest.Record)).TrimStart((char)0xFEFF),
            newId, session, title, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var parent = step.ParentId ?? ParentOfMerge(profile, newest.ChatId, merged.Select(r => r.ChatId).ToHashSet(Same), ct);
        if (parent.Length > 0)
            record = ChatParentText.Set(record, parent, Records(profile.SessionRoot, parent).Select(f => ChatHead.Read(f)?.FirstValue("title")).FirstOrDefault(x => x is not null) ?? "");

        var project = Path.GetDirectoryName(newest.Transcript)!;
        var customTitle = $"{{\"type\":\"custom-title\",\"customTitle\":{JsonText.Quote(title)},\"sessionId\":\"{session}\"}}";
        // transcript, sidecar folders, then the record last (Claude lists a chat only once it is there), as one unit
        InTransaction("chat-merge", txn =>
        {
            writer.WriteText(Path.Combine(project, session + ".jsonl"), string.Join("\n", lines.Append(customTitle)) + "\n", txn);
            CopySidecars(sources.Select(s => s.Transcript), Path.Combine(project, session), txn);
            writer.WriteText(Path.Combine(Path.GetDirectoryName(newest.Record)!, newId + ".json"), record, txn);
        });

        // from here the new chat stands: what cannot be archived stays beside it and is reported
        var done = new List<BatchRow>();
        var gone = new HashSet<string>(Same);
        var users = Transcripts(all, profile.Id, merged.Select(r => r.ChatId).ToHashSet(Same), ct);
        foreach (var row in merged)
        {
            var reason = "";
            try
            {
                Archive(profile, row.ChatId, users);
                gone.Add(row.ChatId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { reason = $"not archived: {ex.Message}"; }
            done.Add(row with { Status = Done, Reason = reason });
        }
        done.AddRange(Reattach(profile, rows.Where(r => r.Kind == "reattach").ToList(), newId, gone));
        return done;
    }

    private static bool InUse(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
    }

    private string ParentOfMerge(ChatProfile profile, string newest, HashSet<string> merged, CancellationToken ct)
    {
        var world = new World([profile], ct);
        return world.Above(world.Chats(profile), newest).FirstOrDefault(a => !merged.Contains(a)) ?? "";
    }

    // a child moves only when the chat above it really went to the archive
    private List<BatchRow> Reattach(ChatProfile profile, List<BatchRow> children, string newId, HashSet<string> gone)
    {
        var done = new List<BatchRow>();
        foreach (var row in children)
        {
            try
            {
                var record = Records(profile.SessionRoot, row.ChatId).FirstOrDefault() ?? throw new IOException("Its file is gone.");
                var head = ChatHead.Read(record);
                // where it is drawn: "Nest under" first, when that chat is one of the merged ones or still listed
                var placed = head?.FirstValue("displayParentSessionId");
                var above = placed is not null && (gone.Contains(placed) || Records(profile.SessionRoot, placed).Count > 0) ? placed
                    : head?.Values.GetValueOrDefault("lineageDetached") is true ? ""
                    : head?.SpawnedFrom?.FirstValue("sessionId") ?? head?.FirstValue("forkedFromSessionId") ?? "";
                if (!gone.Contains(above)) done.Add(row with { Status = Skipped, Reason = "The chat above it was not archived, so it stays where it is." });
                else
                {
                    InTransaction("chat-parent", txn => SetParent(profile, row.ChatId, newId, txn));
                    done.Add(row with { Status = Done });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { done.Add(row with { Status = Failed, Reason = ex.Message }); }
        }
        return done;
    }

    // sources go oldest first; a later file with the same relative path gets its session id's first 8 characters as a prefix.
    // Links are not followed.
    private void CopySidecars(IEnumerable<string> transcripts, string newFolder, WriteTxn txn)
    {
        var taken = new HashSet<string>(Same);
        foreach (var transcript in transcripts)
        {
            var id = Path.GetFileNameWithoutExtension(transcript);
            var folder = new DirectoryInfo(Path.Combine(Path.GetDirectoryName(transcript)!, id));
            foreach (var file in FolderFiles(folder))
            {
                var target = Path.Combine(newFolder, Path.GetRelativePath(folder.FullName, file.FullName));
                if (!taken.Add(target))
                {
                    target = Path.Combine(Path.GetDirectoryName(target)!, id[..Math.Min(8, id.Length)] + "-" + Path.GetFileName(target));
                    taken.Add(target);
                }
                writer.CopyFrom(target, file.FullName, txn);
            }
        }
    }

    private static IEnumerable<FileInfo> FolderFiles(DirectoryInfo folder) =>
        !folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint) ? []
        : folder.GetFiles().Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint)).Concat(folder.GetDirectories().SelectMany(FolderFiles));
}
