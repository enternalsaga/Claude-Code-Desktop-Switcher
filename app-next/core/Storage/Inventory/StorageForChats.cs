namespace Switcher.Core;

/// <summary>A row of a chat list. Harness: claude, codex or antigravity. ProfileId "": a command-line chat of Claude.</summary>
public sealed record StorageChatPick(string Harness, string ProfileId, string ChatId, string Title = "");

public sealed record StorageChatMiss(StorageChatPick Pick, string Reason);

/// <summary>Keys: the sessions of the picks, each once, in their order. Missing: the picks that have none.</summary>
public sealed record StorageChats(StorageInventoryResult Scan, IReadOnlyList<string> Keys, IReadOnlyList<StorageChatMiss> Missing);

/// <summary>
/// UI-42A: the sessions of picked chats only, built by the same code as a scan, so that an action of the chat list works on
/// what an action of the Storage page would. Records and databases are read; only the picked chats' own folders are measured.
/// </summary>
public static partial class StorageInventory
{
    public static StorageChats ForChats(StorageRoots roots, IReadOnlyList<StorageChatPick> picks, ScanCache cache, CancellationToken ct = default)
    {
        if (picks.FirstOrDefault(p => p.Harness is not ("claude" or "codex" or "antigravity")) is { } unknown)
            throw new StorageException($"unknown harness '{unknown.Harness}'");
        var scan = new Scan(cache, null, [], ct);
        var sessions = new List<StorageSession>();
        var found = new StorageSession?[picks.Count];
        var reasons = new string?[picks.Count];

        var claude = Enumerable.Range(0, picks.Count).Where(i => picks[i].Harness == "claude").ToList();
        if (claude.Count > 0) ClaudePicks(roots, scan, picks, claude, sessions, found, reasons);

        foreach (var group in Enumerable.Range(0, picks.Count).Where(i => picks[i].Harness != "claude")
                     .GroupBy(i => (picks[i].Harness, Profile: picks[i].ProfileId.ToLowerInvariant())))
        {
            var codex = group.Key.Harness == "codex";
            var homes = (codex ? roots.CodexHomes : roots.AgyDirs).Where(h => Same.Equals(h.Id, group.Key.Profile)).ToList();
            var wanted = group.Select(i => picks[i].ChatId).ToHashSet(Same);
            var built = (codex ? Codex(homes, scan, wanted) : Antigravity(homes, scan, wanted)).ToList();
            sessions.AddRange(built);
            foreach (var i in group) found[i] = built.FirstOrDefault(s => Same.Equals(s.Id, picks[i].ChatId));
        }
        // half of what was asked for would be confirmed as the whole
        ct.ThrowIfCancellationRequested();

        var result = new StorageInventoryResult(sessions, [], new Dictionary<string, StorageTotal>(), sessions.Sum(s => s.Bytes),
            sessions.Sum(s => s.Parts.Sum(p => p.Files)), cache.Reads, 0, DateTimeOffset.Now, false, scan.Warnings, scan.Earlier);
        var missing = Enumerable.Range(0, picks.Count).Where(i => found[i] is null)
            .Select(i => new StorageChatMiss(picks[i], reasons[i] ?? NoLongerThere)).ToList();
        return new(result, found.OfType<StorageSession>().Select(s => s.Key).Distinct(StringComparer.Ordinal).ToList(), missing);
    }

    // a Desktop row is a record, and its session is the transcript the record names; a command-line row is a transcript
    private static void ClaudePicks(StorageRoots roots, Scan scan, IReadOnlyList<StorageChatPick> picks, List<int> mine,
        List<StorageSession> sessions, StorageSession?[] found, string?[] reasons)
    {
        var refs = ProfileRefs(roots.ClaudeProfiles, scan);
        var ids = new Dictionary<int, string>();
        foreach (var i in mine)
        {
            var pick = picks[i];
            if (pick.ProfileId.Length == 0)
            {
                // listed by a record since the list was read: the row on screen is no longer a chat of its own
                if (refs.Any(r => Same.Equals(Current(r), pick.ChatId) || (r.Meta.Prior ?? []).Contains(pick.ChatId, Same)))
                    reasons[i] = ChangedSinceScan;
                else ids[i] = pick.ChatId;
                continue;
            }
            // under two accounts of a profile the list shows the record written last (CodeSessions.List)
            var record = refs.Where(r => Same.Equals(r.ProfileId, pick.ProfileId) && Same.Equals(Path.GetFileNameWithoutExtension(r.File.Name), pick.ChatId))
                .OrderByDescending(r => r.File.LastWriteTimeUtc).ThenBy(r => r.File.FullName, Same).FirstOrDefault();
            if (record is not null) ids[i] = Current(record);
        }
        var built = Claude(roots, scan, refs, ids.Values.ToHashSet(Same));
        sessions.AddRange(built);
        foreach (var (i, id) in ids) found[i] = built.FirstOrDefault(s => Same.Equals(s.Id, id));
    }
}
