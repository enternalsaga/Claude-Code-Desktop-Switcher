using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>Reason: no-record, archived or listed-in-other-profile. LastActivity is ISO-8601 UTC.</summary>
public sealed record MissingChat(string Harness, string ProfileId, string Id, string Path, string Reason, bool Fixable, string Title, string LastActivity);

/// <summary>A record that lists a CLI session: where it is and whether it is archived there.</summary>
public sealed record ListedRecord(string Path, string Root, bool Archived);

/// <summary>
/// Which Claude transcripts are on disk but not listed, and why (the Claude part of Find-MissingChats; the Codex part goes with
/// the Codex service). Reads only, never throws: an error gives an empty list and one log line.
/// </summary>
public static class MissingChats
{
    private static readonly Regex Guid = new(@"\A([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\.jsonl\z",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// <paramref name="sessionRoot"/> is the profile's own record folder, <paramref name="allRoots"/> those of every profile,
    /// <paramref name="claudeHome"/> the .claude folder.
    /// </summary>
    public static List<MissingChat> FindClaude(string profileId, string sessionRoot, IEnumerable<string> allRoots, string claudeHome,
        bool includeListedElsewhere = false, Action<string>? log = null, IProgress<CoreProgress>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            var projects = new DirectoryInfo(System.IO.Path.Combine(claudeHome, "projects"));
            if (!projects.Exists) return [];
            var index = ListedIndex(allRoots, ct);
            var items = new List<MissingChat>();
            var files = projects.GetDirectories().SelectMany(d => d.GetFiles("*.jsonl")).ToList();
            var done = 0;
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                if (done++ % 50 == 0) progress?.Report(new CoreProgress(done - 1, files.Count, "Reading transcripts…"));
                var match = Guid.Match(file.Name);
                if (!match.Success) continue;
                var id = match.Groups[1].Value;
                var reason = "";
                if (!index.TryGetValue(id, out var records)) reason = "no-record";
                else
                {
                    var own = records.Where(r => SameFolder(r.Root, sessionRoot)).ToList();
                    if (own.Count > 0 && own.All(r => r.Archived)) reason = "archived";
                    else if (own.Count == 0 && includeListedElsewhere) reason = "listed-in-other-profile";
                }
                if (reason.Length == 0) continue;
                var facts = Transcript.Facts(file.FullName);
                items.Add(new MissingChat("claude", profileId, id, file.FullName, reason, reason == "no-record",
                    facts.TitleFound ? facts.Title : "", file.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));
            }
            return [.. items.OrderByDescending(i => i.LastActivity, StringComparer.Ordinal)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.Invoke($"Find-MissingChats (claude) failed: {ex.Message}");
            return [];
        }
    }

    /// <summary>Every CLI session id some record lists: its cliSessionId and those in priorCliSessionIds.</summary>
    public static Dictionary<string, List<ListedRecord>> ListedIndex(IEnumerable<string> roots, CancellationToken ct = default)
    {
        var index = new Dictionary<string, List<ListedRecord>>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            var files = new DirectoryInfo(root).GetDirectories().SelectMany(a => Entries(a.GetDirectories))
                .SelectMany(o => Entries(() => o.GetFiles("local_*.json")));
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var head = ChatHead.Read(file.FullName);
                var record = new ListedRecord(file.FullName, root, head?.Values.GetValueOrDefault("isArchived") is true);
                if (head?.Values.GetValueOrDefault("cliSessionId") is string { Length: > 0 } cli) Add(index, cli, record);
                string text;
                try { text = Encoding.UTF8.GetString(ChatReader.ReadShared(file.FullName)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if (!text.Contains("priorCliSessionIds", StringComparison.Ordinal)) continue;
                var array = Regex.Match(text, "\"priorCliSessionIds\"\\s*:\\s*\\[([^\\]]*)\\]");
                if (array.Success)
                    foreach (Match m in Regex.Matches(array.Groups[1].Value, "\"([^\"]+)\"")) Add(index, m.Groups[1].Value, record);
            }
        }
        return index;
    }

    // shared chats leave junctions in the record folders, and one whose target is gone has nothing to list
    private static T[] Entries<T>(Func<T[]> list)
    {
        try { return list(); }
        catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException) { return []; }
    }

    private static void Add(Dictionary<string, List<ListedRecord>> index, string id, ListedRecord record)
    {
        if (!index.TryGetValue(id, out var list)) index[id] = list = [];
        list.Add(record);
    }

    private static bool SameFolder(string a, string b) =>
        a.Length > 0 && b.Length > 0 && a.TrimEnd('\\').Equals(b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}
