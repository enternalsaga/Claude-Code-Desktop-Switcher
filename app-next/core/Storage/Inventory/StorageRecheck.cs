namespace Switcher.Core;

public sealed record StorageRefusal(StorageSession Session, string Reason);

/// <summary>A key the held scan does not have is in neither list.</summary>
public sealed record StorageRecheckResult(IReadOnlyList<StorageSession> Sessions, IReadOnlyList<StorageRefusal> Refused);

/// <summary>
/// UI-39: an action takes its sessions from the last scan and looks again at those only: their parts, files the scan did not
/// see, a Codex thread row, and for Claude what the profile records say now. Anything different refuses the row.
/// Not searched for: a Codex rollout of the same thread that appeared at a second path.
/// </summary>
public static partial class StorageInventory
{
    public const string ChangedSinceScan = "This session changed since the scan. Scan again.";
    public const string NoLongerThere = "This session is no longer there. Scan again.";

    public static StorageRecheckResult Recheck(StorageRoots roots, StorageInventoryResult held, IReadOnlyList<string> keys, ScanCache cache,
        CancellationToken ct = default) => Recheck(roots, held, keys, cache, DirMeasure.Entries, ct);

    internal static StorageRecheckResult Recheck(StorageRoots roots, StorageInventoryResult held, IReadOnlyList<string> keys, ScanCache cache,
        Func<string, IReadOnlyList<FileSystemInfo>> list, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(StringComparer.Ordinal);
        var picked = held.Sessions.Where(s => wanted.Contains(s.Key)).ToList();
        var scan = new Scan(cache, null, [], ct);
        var records = picked.Any(s => s.Harness == "claude") ? ProfileRefs(roots.ClaudeProfiles, scan) : [];
        // only the names of the folders under projects: what is inside them is not walked
        var slugs = picked.Any(s => s.Harness == "claude")
            ? list(roots.ClaudeProjects).OfType<DirectoryInfo>().Select(d => d.FullName).ToList()
            : [];

        var sessions = new List<StorageSession>();
        var refused = new List<StorageRefusal>();
        foreach (var session in picked)
        {
            ct.ThrowIfCancellationRequested();
            var now = session;
            var why = Parts(session);
            if (why.Length == 0)
                why = session.Harness switch
                {
                    "claude" when session.Profiles.Any(p => CockpitInstances.IsCockpit(p.Id)) => CockpitNow(session, roots, scan),
                    "claude" => ClaudeNow(ref now, records, slugs, held),
                    "codex" => CodexNow(ref now, roots, scan),
                    "gemini" => GeminiNow(session, roots, scan),
                    _ => AgyNow(ref now, roots, scan, list),
                };
            if (why.Length > 0) refused.Add(new(session, why));
            else sessions.Add(now);
        }
        return new(sessions, refused);
    }

    private static bool Exists(StoragePart part) => part.Kind == "dir" ? Directory.Exists(part.Path) : File.Exists(part.Path);

    // a database row is not measured: its database changes all the time
    private static string Parts(StorageSession session)
    {
        var parts = session.Parts.Where(p => p.Kind != "row").ToList();
        if (parts.Count > 0 && !parts.Any(Exists)) return NoLongerThere;
        return parts.All(p => Measured(p) == p) ? "" : ChangedSinceScan;
    }

    // the part as it is on disk now; null when it is gone
    private static StoragePart? Measured(StoragePart part)
    {
        if (!Exists(part)) return null;
        if (part.Kind == "file")
        {
            var file = new FileInfo(part.Path);
            return part with { Bytes = file.Length, MTimeTicks = file.LastWriteTimeUtc.Ticks };
        }
        var size = DirMeasure.Measure(part.Path);
        return part with { Bytes = size.Bytes, MTimeTicks = size.NewestTicks, Files = size.Files };
    }

    private static bool Has(StorageSession session, string path) => session.Parts.Any(p => Same.Equals(p.Path, path));

    private static string ClaudeNow(ref StorageSession session, List<ProfileRef> records, List<string> slugs, StorageInventoryResult held)
    {
        var id = session.Id;
        var unreadable = records.Any(r => r.Unreadable);
        var mine = records.Where(r => Same.Equals(Current(r), id)).Select(r => r.File.FullName).ToHashSet(Same);
        if (!mine.SetEquals(session.Parts.Where(p => p.Role == "profile-meta").Select(p => p.Path))) return ChangedSinceScan;
        // as in the scan: with a record that cannot be read, nothing is joined
        var earlier = unreadable ? [] : EarlierOf(records).Where(e => Same.Equals(e.Chat, id)).Select(e => e.Earlier).ToHashSet(Same);
        if (!earlier.SetEquals(held.Earlier?.GetValueOrDefault(id) ?? [])) return ChangedSinceScan;
        if (mine.Count == 0)
        {
            // UI-27: a command-line row a record now lists, as current or earlier, is that chat's
            if (records.Any(r => (r.Meta.Prior ?? []).Contains(id, Same))) return ChangedSinceScan;
            if (unreadable) session = session with { Flags = session.Is with { DbUnreadable = true } };
        }
        foreach (var slug in slugs)
            foreach (var each in earlier.Prepend(id))
            {
                var file = Path.Combine(slug, each + ".jsonl");
                var folder = Path.Combine(slug, each);
                if (File.Exists(file) && !Has(session, file) || Directory.Exists(folder) && !Has(session, folder)) return ChangedSinceScan;
            }
        return "";
    }

    // the instance is still listed, and a fresh look finds the same files
    private static string CockpitNow(StorageSession session, StorageRoots roots, Scan scan)
    {
        var profile = roots.ClaudeProfiles.Where(p => Same.Equals(p.Id, session.Profiles[0].Id)).ToList();
        return SameParts(session, CockpitClaude(profile, scan));
    }

    private static string GeminiNow(StorageSession session, StorageRoots roots, Scan scan)
    {
        if (session.Parts.Count == 0 || !GeminiShape(session, roots.GeminiTmp)) return ChangedSinceScan;
        var project = Path.GetFileName(GeminiProject(session.Parts[0]));
        return SameParts(session, Gemini(roots.GeminiTmp, scan, new HashSet<string>([project], Same)));
    }

    private static string SameParts(StorageSession session, List<StorageSession> built)
    {
        if (built.FirstOrDefault(s => s.Key == session.Key) is not { } now) return NoLongerThere;
        return now.Parts.Select(p => p.Path).ToHashSet(Same).SetEquals(session.Parts.Select(p => p.Path)) ? "" : ChangedSinceScan;
    }

    private static string CodexNow(ref StorageSession session, StorageRoots roots, Scan scan)
    {
        var profile = session.Profiles.Count > 0 ? session.Profiles[0].Id : "";
        if (roots.CodexHomes.FirstOrDefault(h => Same.Equals(h.Id, profile)) is not { } home) return ChangedSinceScan;
        var rows = Rows(Path.Combine(home.Home, "state_5.sqlite"), scan, "The Codex database could not be read", CodexRows, out var unreadable);
        if (unreadable)
        {
            session = session with { Flags = session.Is with { DbUnreadable = true } };
            return "";
        }
        var id = session.Id;
        var row = rows.LastOrDefault(r => Same.Equals(r.Id, id));
        if (row is null != session.Is.NoRow) return ChangedSinceScan;
        if (row is null) return "";
        if (row.Archived != 0 != session.Is.CodexArchived) return ChangedSinceScan;
        // Clear and Delete take the rollout from the live database, so one the scan did not have would pass the guard unseen
        if (session.Parts.Any(p => p.Role == "rollout")) return "";
        var thread = CodexChats.ThreadRow(new CodexProfile(home.Id, home.Name, false, home.Home, "", null), id, null);
        return thread is not null && CodexChats.ResolveRollout(CodexChats.Text(thread, "rollout_path")) is not null ? ChangedSinceScan : "";
    }

    private static string AgyNow(ref StorageSession session, StorageRoots roots, Scan scan, Func<string, IReadOnlyList<FileSystemInfo>> list)
    {
        var profile = session.Profiles.Count > 0 ? session.Profiles[0].Id : "";
        if (roots.AgyDirs.FirstOrDefault(h => Same.Equals(h.Id, profile)) is not { } home) return ChangedSinceScan;
        // one flat folder: a -wal or -shm may have appeared
        var files = Conversations(home.Home, list).GetValueOrDefault(session.Id) ?? [];
        var known = session.Parts.Select(p => p.Path).ToHashSet(Same);
        if (files.Any(f => !known.Contains(f.File.FullName))) return ChangedSinceScan;
        var brain = Path.Combine(home.Home, "brain", session.Id);
        if (Directory.Exists(brain) && !Has(session, brain)) return ChangedSinceScan;
        Rows(Path.Combine(home.Home, "conversation_summaries.db"), scan, "The Antigravity summaries could not be read", AgyRows, out var unreadable);
        if (unreadable) session = session with { Flags = session.Is with { DbUnreadable = true } };
        return "";
    }

    /// <summary>The held scan after our own action changed these sessions in place: their parts measured again.</summary>
    public static StorageInventoryResult Remeasure(StorageRoots roots, StorageInventoryResult held, IReadOnlyList<string> keys)
    {
        var wanted = keys.ToHashSet(StringComparer.Ordinal);
        return held with
        {
            Sessions = held.Sessions.Select(s =>
            {
                if (!wanted.Contains(s.Key)) return s;
                var parts = s.Parts.Select(p => p.Kind == "row" ? p : Measured(p)).OfType<StoragePart>().ToList();
                // a database we wrote may have gained or lost its -wal
                if (s.Harness == "antigravity" && s.Profiles.Count > 0 && roots.AgyDirs.FirstOrDefault(h => Same.Equals(h.Id, s.Profiles[0].Id)) is { } home)
                    parts.AddRange((Conversations(home.Home).GetValueOrDefault(s.Id) ?? [])
                        .Where(f => !parts.Any(p => Same.Equals(p.Path, f.File.FullName)))
                        .Select(f => new StoragePart(f.Role, f.File.FullName, "file", f.File.Length, f.File.LastWriteTimeUtc.Ticks)));
                return s with { Parts = parts, Bytes = parts.Sum(p => p.Bytes) };
            }).ToList(),
        };
    }

    /// <summary>
    /// Sessions built later join those held, the newer of a key winning. Only their earlier ids are replaced: those of a
    /// session that was not built again stay as they were, so a change in them still refuses it.
    /// </summary>
    public static StorageInventoryResult Merge(StorageInventoryResult held, StorageInventoryResult newer)
    {
        var keys = newer.Sessions.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        var earlier = new Dictionary<string, IReadOnlyList<string>>(held.Earlier ?? new Dictionary<string, IReadOnlyList<string>>(), Same);
        foreach (var id in newer.Sessions.Where(s => s.Harness == "claude").Select(s => s.Id))
            if (newer.Earlier?.GetValueOrDefault(id) is { } ids) earlier[id] = ids;
            else earlier.Remove(id);
        return newer with { Sessions = [.. held.Sessions.Where(s => !keys.Contains(s.Key)), .. newer.Sessions], Earlier = earlier };
    }

    /// <summary>The held scan after we archived or unarchived a Codex thread: the flag, and the rollout where it is now.</summary>
    public static StorageInventoryResult CodexArchived(StorageInventoryResult held, string profileId, string threadId, bool archived, string? rollout) =>
        held with
        {
            Sessions = held.Sessions.Select(s =>
            {
                if (s.Harness != "codex" || !Same.Equals(s.Id, threadId) || s.Profiles.Count == 0 || !Same.Equals(s.Profiles[0].Id, profileId)) return s;
                var parts = s.Parts.Select(p => p.Role != "rollout" || rollout is null ? p : Measured(p with { Path = rollout }) ?? p).ToList();
                return s with { Parts = parts, Bytes = parts.Sum(p => p.Bytes), Flags = s.Is with { CodexArchived = archived } };
            }).ToList(),
        };

    /// <summary>The held scan without sessions that were removed.</summary>
    public static StorageInventoryResult Remove(StorageInventoryResult held, IReadOnlyList<string> keys)
    {
        var gone = keys.ToHashSet(StringComparer.Ordinal);
        return held with { Sessions = held.Sessions.Where(s => !gone.Contains(s.Key)).ToList() };
    }
}
