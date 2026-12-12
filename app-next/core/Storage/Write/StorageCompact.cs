namespace Switcher.Core;

public sealed record CompactSkip(string Path, string Reason);

/// <summary>On-disk bytes of the files that were worked on, before and after.</summary>
public sealed record CompactResult(long BeforeBytes, long AfterBytes, IReadOnlyList<CompactSkip> Skipped);

/// <summary>Chats: how many were picked. Ready: the keys a run would compact now. Sizes are of every picked chat that could be read.</summary>
public sealed record CompactPreview(int Chats, long LogicalBytes, long DiskBytes, int Recent, int Locked,
    IReadOnlyList<string> Ready, IReadOnlyList<CompactSkip> Skipped);

/// <summary>
/// WOF LZX compaction of the files of idle sessions, reversible (UI-50B; the rules of DiskAtlas' compact.py and
/// inspect_unit_strict). A unit is a session's file and dir parts: one bad entry refuses all of it.
/// </summary>
public sealed class StorageCompact(StorageMachine machine, Func<string, string>? fileSystem = null)
{
    private const int MinAgeDays = 30;

    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
        { "session_index.jsonl", "history.jsonl", "conversation_summaries.db", ".credentials.json", "credentials.json", "auth.json" };

    private readonly Func<string, string> fileSystem = fileSystem ?? FileSystemOf;

    /// <summary>The bytes a file takes on disk.</summary>
    public static long DiskBytes(string path) => StorageWof.DiskBytes(path);

    public static bool IsCompacted(string path) => StorageWof.IsCompacted(path);

    /// <summary>Some file of the session is compacted.</summary>
    public static bool IsCompacted(StorageSession session) => Inspect(session) is { Refusal: "" } unit && unit.Files.Any(f => IsCompacted(f));

    private static string FileSystemOf(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(path)!).DriveFormat; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return ""; }
    }

    private sealed record Unit(StorageSession Session, string Name, IReadOnlyList<string> Files, long Newest, string Refusal);

    private static bool IsForbidden(string name) => Forbidden.Contains(name) || name.Contains(".sqlite", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || name.EndsWith("-shm", StringComparison.OrdinalIgnoreCase);

    // every file and folder of the session, failing closed: a link, a forbidden name or anything unreadable refuses it
    private static Unit Inspect(StorageSession session)
    {
        var parts = session.Parts.Where(p => p.Kind != "row").ToList();
        var name = parts.FirstOrDefault()?.Path ?? session.Key;
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var newest = 0L;
        Unit Refused(string why) => new(session, name, [], 0, why);

        var todo = new Stack<FileSystemInfo>(parts.Select(p =>
            p.Kind == "dir" ? (FileSystemInfo)new DirectoryInfo(p.Path) : new FileInfo(p.Path)));
        try
        {
            while (todo.Count > 0)
            {
                var entry = todo.Pop();
                if (!entry.Exists) return Refused("stat_error");
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) return Refused("reparse_point");
                if (IsForbidden(entry.Name)) return Refused("forbidden_file");
                newest = Math.Max(newest, entry.LastWriteTimeUtc.Ticks);
                if (entry is DirectoryInfo dir)
                    foreach (var child in dir.GetFileSystemInfos()) todo.Push(child);
                else files.Add(entry.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Refused("unreadable"); }
        return new(session, name, files.Order(StringComparer.OrdinalIgnoreCase).ToList(), newest, "");
    }

    // why this unit is left alone, or "" to work on it
    private string Refusal(Unit unit, bool compress, StorageGuardOptions options)
    {
        if (unit.Refusal.Length > 0) return unit.Refusal;
        if (unit.Files.Any(machine.Locked)) return "locked";
        if (compress && unit.Newest > machine.Now.UtcDateTime.AddDays(-MinAgeDays).Ticks) return "recent";
        var session = unit.Session;
        // the 30 days above are the age rule; the guard's last minutes are not one for Uncompact
        var safety = StorageGuard.Check(session, options with { IncludeRecent = [session.Key] }, machine);
        if (!safety.Safe) return safety.Reason;
        // the guard leaves a running Codex to the writes themselves
        var codex = options.Running?.Of("codex") ?? [];
        return session.Harness == "codex" && session.Profiles.Where(p => codex.Contains(p.Id, StringComparer.OrdinalIgnoreCase))
            .Select(p => p.Name).ToList() is { Count: > 0 } open
            ? $"Close {string.Join(", ", open)} first: its app is running." : "";
    }

    private List<Unit> Units(IReadOnlyList<StorageSession> sessions, CancellationToken cancel)
    {
        var units = sessions.Select(s => { cancel.ThrowIfCancellationRequested(); return Inspect(s); }).ToList();
        // the whole run is refused before anything is touched
        foreach (var root in units.SelectMany(u => u.Files).Select(Path.GetPathRoot).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var format = fileSystem(root!);
            if (!format.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                throw new StorageException($"not_ntfs: Compact needs an NTFS drive; {root} is {(format.Length > 0 ? format : "unknown")}.");
        }
        return units;
    }

    /// <summary>What Compact would work on now. Writes nothing.</summary>
    public CompactPreview Preview(IReadOnlyList<StorageSession> sessions, StorageGuardOptions options, CancellationToken cancel = default)
    {
        long logical = 0, disk = 0;
        var ready = new List<string>();
        var skipped = new List<CompactSkip>();
        foreach (var unit in Units(sessions, cancel))
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var file in unit.Files)
                try
                {
                    logical += new FileInfo(file).Length;
                    disk += DiskBytes(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (Refusal(unit, true, options) is { Length: > 0 } why) skipped.Add(new(unit.Name, why));
            else ready.Add(unit.Session.Key);
        }
        return new(sessions.Count, logical, disk, skipped.Count(s => s.Reason == "recent"), skipped.Count(s => s.Reason == "locked"), ready, skipped);
    }

    public CompactResult Compact(IReadOnlyList<StorageSession> sessions, StorageGuardOptions options,
        IProgress<CoreProgress>? progress = null, CancellationToken cancel = default) => Run(sessions, true, options, progress, cancel);

    public CompactResult Uncompact(IReadOnlyList<StorageSession> sessions, StorageGuardOptions options,
        IProgress<CoreProgress>? progress = null, CancellationToken cancel = default) => Run(sessions, false, options, progress, cancel);

    // a stopped run ends between two files and reports what it did
    private CompactResult Run(IReadOnlyList<StorageSession> sessions, bool compress, StorageGuardOptions options,
        IProgress<CoreProgress>? progress, CancellationToken cancel)
    {
        long before = 0, after = 0;
        var skipped = new List<CompactSkip>();
        var units = Units(sessions, cancel);
        var total = units.Sum(u => u.Files.Count);
        var done = 0;
        foreach (var unit in units)
        {
            if (cancel.IsCancellationRequested) break;
            // asked for each unit as its turn comes: a file opened during the run is seen
            if (Refusal(unit, compress, options) is { Length: > 0 } why)
            {
                skipped.Add(new(unit.Name, why));
                done += unit.Files.Count;
                continue;
            }
            foreach (var file in unit.Files)
            {
                if (cancel.IsCancellationRequested) break;
                progress?.Report(new CoreProgress(++done, total, unit.Session.Title));
                try
                {
                    var was = DiskBytes(file);
                    // an empty file has nothing to move
                    if (new FileInfo(file).Length > 0)
                    {
                        if (compress) StorageWof.Compact(file);
                        else StorageWof.Uncompact(file);
                    }
                    before += was;
                    after += DiskBytes(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(new(file, ex.Message)); }
            }
        }
        return new(before, after, skipped);
    }
}
