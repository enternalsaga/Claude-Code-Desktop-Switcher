using Switcher.Core;

namespace Switcher;

[Bridge("storage.target")] public sealed record StorageTargetRequest : IRequest<StorageTargetView>;
/// <summary>Measures every session. job.cancel stops it and the sessions measured so far come back.</summary>
[Bridge("storage.scan")] public sealed record StorageScanRequest : IJobRequest<StorageView>;
[Bridge("storage.archived")] public sealed record StorageArchivedRequest : IJobRequest<StorageArchivedView>;

/// <summary>Null <paramref name="Text"/>: no archive target has been chosen.</summary>
public sealed record StorageTargetView(string? Text);

/// <summary>State: idle, recent (used in the last 30 minutes) or unreadable (its profile's database could not be read).</summary>
public sealed record StorageRow(string Key, string Title, string Harness, IReadOnlyList<string> Profiles, long Bytes,
    double? LastActivity, string When, string Folder, string State, string Source, bool Archived);

/// <summary>Null <paramref name="Shared"/> and <paramref name="AppData"/>: the group has none of its own (CLI / no profile).</summary>
public sealed record StorageProfileRow(string Name, string Harness, int Sessions, long Bytes, long? Shared, long? AppData);

/// <summary>Sessions and Bytes count a session shared by several profiles once.</summary>
public sealed record StorageView(IReadOnlyList<StorageProfileRow> Profiles, IReadOnlyList<StorageRow> Sessions, long Bytes, int Files,
    double Seconds, DateTime ScannedAt, bool Cancelled, IReadOnlyList<string> Warnings);

/// <summary>Source: local, drive or the name of another machine. InScan is told apart in the page, which has the scan.</summary>
public sealed record StorageArchivedRow(string Key, string Title, string Harness, long Bytes, long Saved, string ArchivedAt, string Source);
public sealed record StorageArchivedView(IReadOnlyList<StorageArchivedRow> Rows, IReadOnlyList<string> Notes);

/// <summary>One place archives are listed from. <paramref name="Source"/> names a row of it.</summary>
public sealed record StorageArchiveList(string Name, Func<ArchiveRow, string> Source, Func<IReadOnlyList<ArchiveRow>> Rows,
    Func<IArchiveStore>? Store = null);

/// <summary>The sessions of the last storage.scan (UI-39): what the page shows, and what its actions start from.</summary>
public sealed class HeldScan
{
    public static readonly HeldScan Shared = new();

    /// <summary>UI-42A: what the plans of the chat list built.</summary>
    public static readonly HeldScan SharedChats = new();
    private readonly object gate = new();
    private StorageInventoryResult? last;

    public StorageInventoryResult? Last { get { lock (gate) return last; } }

    public void Keep(StorageInventoryResult scan) { lock (gate) last = scan; }

    /// <summary>Adds sessions built later to what is held, and returns what is held then.</summary>
    public StorageInventoryResult Merge(StorageInventoryResult built)
    {
        lock (gate) return last = last is null ? built : StorageInventory.Merge(last, built);
    }

    /// <summary>After an action of ours, on what is held then: a scan that finished meanwhile is not replaced by an older one.</summary>
    public void Change(Func<StorageInventoryResult, StorageInventoryResult> change)
    {
        lock (gate)
            if (last is not null) last = change(last);
    }
}

/// <summary>What the Storage calls work with; tests hand in temp folders.</summary>
public sealed record StorageContext(Func<StorageRoots> Roots, string CachePath, Func<ArchiveTargetSetting?> Target,
    Func<IEnumerable<StorageArchiveList>> Archives, Func<DateTimeOffset> Clock)
{
    public HeldScan Held { get; init; } = new();
}

/// <summary>The Storage page's reads. Nothing is written but the scan cache of the switcher's own folder.</summary>
public static class StorageEndpoints
{
    private const int RecentMinutes = 30;

    public static void Register(Dispatcher calls) => Register(calls, Here);

    /// <summary>The context is asked for on each call, so that a changed profile or setting is seen.</summary>
    public static void Register(Dispatcher calls, Func<StorageContext> context)
    {
        calls.Handle<StorageTargetRequest, StorageTargetView>(_ => Task.Run(() => new StorageTargetView(context().Target() switch
        {
            null => null,
            { Kind: "drive" } => "Google Drive (encrypted)",
            var local => local.Path,
        })));
        calls.HandleJob<StorageScanRequest, StorageView>((_, progress, cancel) => Task.Run(() => Scan(context(), progress, cancel)));
        calls.HandleJob<StorageArchivedRequest, StorageArchivedView>((_, _, cancel) => Task.Run(() => Archived(context(), cancel)));
    }

    private static StorageView Scan(StorageContext c, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        var cache = ScanCache.Load(c.CachePath);
        var scan = StorageInventory.Get(c.Roots(), cache, progress, cancel);
        c.Held.Keep(scan);
        var warnings = scan.Warnings.ToList();
        try { cache.Save(c.CachePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warnings.Add($"The scan cache was not saved: {ex.Message}"); }

        var stats = StorageStats.From(scan);
        var profiles = stats.ByProfile
            .Select(p => new StorageProfileRow(p.Name, p.Harness, p.Sessions, p.SessionBytes, p.SharedBytes, p.AppDataBytes))
            .Append(new StorageProfileRow("CLI / no profile", "claude", stats.CliOnly.Sessions, stats.CliOnly.Bytes, null, null))
            .ToList();
        var now = c.Clock();
        var rows = scan.Sessions.Select(s => Row(s, now)).OrderByDescending(r => r.Bytes).ToList();
        return new(profiles, rows, scan.Bytes, scan.Files, scan.Seconds, scan.ScannedAt.UtcDateTime, scan.Cancelled, warnings);
    }

    // a read-only hint: every action checks the session again with StorageGuard before it touches it
    private static StorageRow Row(StorageSession s, DateTimeOffset now)
    {
        var written = s.Parts.Select(p => p.MTimeTicks).DefaultIfEmpty(0).Max();
        var recent = written > 0 && now.UtcTicks - written < RecentMinutes * TimeSpan.TicksPerMinute ||
                     s.LastActivity is > 0 and var last && now.ToUnixTimeMilliseconds() - last < RecentMinutes * 60000L;
        return new(s.Key, s.Title, s.Harness, s.Profiles.Select(p => p.Name).ToList(), s.Bytes, s.LastActivity,
            s.LastActivity is { } at ? ChatStatuses.FormatWhen(at, now.LocalDateTime) : "",
            Path.GetFileName((s.Cwd ?? "").TrimEnd('\\', '/')), s.Is.DbUnreadable ? "unreadable" : recent ? "recent" : "idle", s.Source,
            s.Harness == "codex" && s.Is.CodexArchived);
    }

    private static StorageArchivedView Archived(StorageContext c, CancellationToken cancel)
    {
        var rows = new List<StorageArchivedRow>();
        var notes = new List<string>();
        foreach (var list in c.Archives())
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                rows.AddRange(list.Rows().Select(r => new StorageArchivedRow(r.Key, r.Title.Length > 0 ? r.Title : r.Key, r.Harness,
                    r.Bytes, Math.Max(0, r.Bytes - r.ZipBytes), r.ArchivedAt, list.Source(r))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notes.Add($"{list.Name}: {ex.Message}");
            }
        }
        return new(rows.OrderByDescending(r => r.ArchivedAt, StringComparer.OrdinalIgnoreCase).ToList(), notes);
    }

    internal static StorageContext Here()
    {
        var folders = InstallFolders.Current();
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var home = Path.Combine(folders.LocalAppData, "ClaudeProfiles", ".switcher");
        var settings = new SettingsStore(Path.Combine(folders.LocalAppData, "ClaudeProfiles", "settings.json"));
        var claudeHome = Path.Combine(user, ".claude");

        StorageRoots Roots()
        {
            var install = new InstallDetection(new WindowsClaudeSystem(), folders).Resolve(settings, allowCache: true);
            var paths = new ProfilePaths(folders.LocalAppData, install?.DefaultProfilePath ?? Path.Combine(folders.AppData, "Claude"), install?.IsMsix ?? false);
            // sizes need no processes, so none are asked for
            var none = new Dictionary<string, int>();
            var codex = new CodexProfiles(user, settings, () => none, new ProfileGuard(new RunningMap(new WmiProcessSource())));
            var agy = new AgyProfiles(Path.Combine(folders.LocalAppData, "Programs"), user, settings,
                _ => new AgyRunning(new Dictionary<string, int>(), false), _ => null);
            return StorageInventory.Roots(claudeHome, ChatProfile.From(new ProfilesList(paths, settings, () => none), paths),
                codex.Get(), agy.Get().Select(a => new StorageHome(a.Id, a.Name, a.DataDir, a.Kind)).ToList(),
                CockpitInstances.Read(user, Console.WriteLine), Path.Combine(user, ".gemini", "tmp"));
        }

        return new(Roots, Path.Combine(home, "storage-cache.json"), () => ArchiveTargetSetting.Get(settings),
            () => ArchiveLists(settings, home),() => DateTimeOffset.UtcNow) { Held = HeldScan.Shared };
    }

    // the local folder when that is the target, and every machine's archives on Drive when sync is set up here
    private static IEnumerable<StorageArchiveList> ArchiveLists(SettingsStore settings, string home)
    {
        var sync = new SyncSettings(settings, new DriveFsSystem());
        if (ArchiveTargetSetting.Get(settings) is { Kind: "local" } target)
            yield return new("Local archives", _ => "local",
                () => new LocalArchiveStore(target.Path, "").List(),
                () => new LocalArchiveStore(target.Path, sync.Machine().Id));

        var root = sync.Root().Path;
        if (root is null || !File.Exists(Path.Combine(root, "sync.json")) || !File.Exists(Path.Combine(home, "sync-key.bin"))) yield break;
        DriveArchiveStore Open()
        {
            var store = new SyncStore(root, sync, home);
            var kdf = store.ReadKdf() ?? throw new SyncException("sync-not-set-up: there is no sync.json in the sync folder.");
            var key = SyncKeyCache.Get(kdf, Path.Combine(home, "sync-key.bin")) ?? throw new SyncException("The key of the sync folder does not open it.");
            return new DriveArchiveStore(root, sync.Machine().Id, key, store.MachineNames);
        }

        yield return new("Drive archives",
            r => r.MachineId.Equals(sync.Machine().Id, StringComparison.OrdinalIgnoreCase) ? "drive" : r.MachineName ?? r.MachineId,
            () => Open().List(allMachines: true), Open);
    }
}
