using System.Globalization;
using System.Text;

namespace Switcher.Core;

/// <summary>A new title for one chat. ProfileId "" is a command-line chat, whose ChatId is its session id.</summary>
public sealed record RenameItem(string ProfileId, string ChatId, string Title);

public static class ChatTitle
{
    /// <summary>A title is one line.</summary>
    public static string OneLine(string title) => string.Join(' ', title.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
}

/// <summary>Status: done, skipped or failed.</summary>
/// <summary>WaitFor: the profiles whose being open is all that keeps this row from being written; null otherwise.</summary>
public sealed record RenameResult(string ProfileId, string ChatId, string Status, string Reason = "", IReadOnlyList<string>? WaitFor = null);

public sealed partial class ChatPipeline
{
    private const string TranscriptInUse = "transcript-in-use";

    /// <summary>
    /// Renames chats, each on its own: no app is closed for it. A record gets what Claude Desktop writes for a rename of the
    /// user; the transcript, which every profile and the command line share, only ever gets a custom-title line appended.
    /// </summary>
    /// <param name="cliFolders">The folders of the running command-line tools (<see cref="ClaudeCliFolders"/>).</param>
    public IReadOnlyList<RenameResult> Rename(IReadOnlyList<RenameItem> items, IReadOnlyList<string> cliFolders)
    {
        var all = profiles();
        var idle = new Dictionary<string, IdleResult>(Same);
        IdleResult Idle(ChatProfile p) => idle.TryGetValue(p.Id, out var known) ? known : idle[p.Id] = state.Check(p.Path);
        return items.Select(item =>
        {
            var row = new RenameResult(item.ProfileId, item.ChatId, Skipped);
            var title = ChatTitle.OneLine(item.Title);
            if (title.Length == 0) return row with { Reason = "empty" };
            try
            {
                return item.ProfileId.Length == 0 ? RenameCli(row, title, cliFolders) : RenameRecord(row, title, all, Idle, cliFolders);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"Rename of {item.ChatId} failed: {ex.Message}");
                return row with { Status = Failed, Reason = ex.Message };
            }
        }).ToList();
    }

    /// <summary>UI-43: the profiles that have to be closed for these renames: each row's own and every other that lists its transcript.</summary>
    public IReadOnlyList<QueueProfile> RenameProfiles(IReadOnlyList<RenameItem> items)
    {
        var all = profiles();
        return items.SelectMany(item =>
        {
            var profile = all.FirstOrDefault(p => Same.Equals(p.Id, item.ProfileId));
            if (profile is null) return [];
            var files = Records(profile.SessionRoot, item.ChatId);
            var cli = files.Count == 0 ? null : ChatHead.Read(files[0])?.FirstValue("cliSessionId");
            var sharing = cli is null || Transcript(cli) is null ? [] : all.Where(p => !Same.Equals(p.Id, profile.Id) && Lists(p, cli));
            return sharing.Prepend(profile);
        }).DistinctBy(p => p.Id, Same).Select(p => new QueueProfile("claude", p.Id, p.Name)).ToList();
    }

    private RenameResult RenameCli(RenameResult row, string title, IReadOnlyList<string> cliFolders)
    {
        if (!Guid.TryParse(row.ChatId, out _) || Transcript(row.ChatId) is not { } transcript) return row with { Reason = "row-gone" };
        var meta = StorageMetaReader.Transcript(transcript);
        if (StorageGuard.CliBlockReason(meta.Cwd, cliFolders) is { Length: > 0 } busy) return row with { Reason = busy };
        if (meta.Title == title) return row with { Reason = "unchanged" };
        AppendTitle(transcript, row.ChatId, title);
        return row with { Status = Done };
    }

    private RenameResult RenameRecord(RenameResult row, string title, IReadOnlyList<ChatProfile> all,
        Func<ChatProfile, IdleResult> idle, IReadOnlyList<string> cliFolders)
    {
        var profile = all.FirstOrDefault(p => Same.Equals(p.Id, row.ProfileId));
        if (profile is null) return row with { Reason = "no-profile" };
        var files = Records(profile.SessionRoot, row.ChatId);
        var head = files.Count == 0 ? null : ChatHead.Read(files[0]);
        if (head is null) return row with { Reason = "row-gone" };
        if (head.FirstValue("title") == title) return row with { Reason = "unchanged" };
        var open = idle(profile);
        if (!open.Idle && open.Reason != "running") return row with { Reason = open.Reason };

        var cli = head.FirstValue("cliSessionId") ?? "";
        var transcript = Transcript(cli);
        List<ChatProfile> holding = [];
        if (transcript is not null)
        {
            holding = all.Where(p => !Same.Equals(p.Id, profile.Id) && !idle(p).Idle && Lists(p, cli)).ToList();
            // what closing a profile does not lift is said first
            if (StorageGuard.CliBlockReason(head.FirstValue("cwd"), cliFolders) is { Length: > 0 } busy) return row with { Reason = busy };
            if (holding.Any(p => idle(p).Reason != "running")) return row with { Reason = TranscriptInUse };
        }
        if (!open.Idle || holding.Count > 0)
            return row with
            {
                Reason = open.Idle ? TranscriptInUse : "profile-running",
                WaitFor = (open.Idle ? holding : holding.Prepend(profile)).Select(p => p.Id).ToList(),
            };
        // the append comes last: when it fails the records are taken back, and the transcript has nothing to undo
        InTransaction("chat-rename", txn =>
        {
            foreach (var file in files) Rewrite(file, text => Renamed(text, ChatHead.Read(file), title), txn);
            if (transcript is not null) AppendTitle(transcript, cli, title);
        });
        return row with { Status = Done };
    }

    private static bool Lists(ChatProfile profile, string cli) =>
        Directory.Exists(profile.SessionRoot) && CodeSessions.List(profile.SessionRoot, default)
            .Any(s => Same.Equals(ChatHead.Read(s.File)?.FirstValue("cliSessionId"), cli));

    private static string Renamed(string json, ChatHead? head, string title)
    {
        var old = head?.FirstValue("title");
        var previous = (head?.PreviousTitles ?? []).Where(t => t != title && t != old).ToList();
        if (old is not null) previous.Add(old);
        json = SetTopLevel(json, "title", JsonText.Quote(title));
        json = SetTopLevel(json, "titleSource", "\"user\"");
        json = SetTopLevel(json, "titleSetAtMs", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        return SetTopLevel(json, "previousTitles", "[" + string.Join(',', previous.Select(JsonText.Quote)) + "]");
    }

    // replaces the value of a top-level key, or adds the key at the end; every other byte stays
    private static string SetTopLevel(string json, string key, string raw)
    {
        if (ChatParentText.ValueSpan(json, key) is { } at) return json[..at.Start] + raw + json[(at.Start + at.Length)..];
        var before = json.LastIndexOf('}') - 1;
        if (before < 0) throw new IOException("The chat record is not complete; it was left as it is.");
        while (char.IsWhiteSpace(json[before])) before--;
        return json[..(before + 1)] + (json[before] == '{' ? "" : ",") + $"\"{key}\":{raw}" + json[(before + 1)..];
    }

    // a true append: whoever holds the file open keeps writing to the same one, and no byte that is there changes
    private static void AppendTitle(string transcript, string session, string title)
    {
        using var stream = new FileStream(transcript, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var cut = false;
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            cut = stream.ReadByte() != '\n';
        }
        stream.Seek(0, SeekOrigin.End);
        stream.Write(Encoding.UTF8.GetBytes((cut ? "\n" : "") +
            $"{{\"type\":\"custom-title\",\"customTitle\":{JsonText.Quote(title)},\"sessionId\":{JsonText.Quote(session)}}}\n"));
    }
}
