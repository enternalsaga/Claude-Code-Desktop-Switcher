using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Switcher.Core;

namespace Switcher;

[Bridge("storage.target.options")] public sealed record StorageTargetOptionsRequest : IRequest<StorageTargetOptions>;
[Bridge("storage.target.set", Write = true)] public sealed record StorageTargetSetRequest(string Kind, string Path) : IRequest<StorageTargetView>;
/// <summary>What <paramref name="Action"/> (archive, delete, trim, summarize or clear) would do to these sessions. Writes nothing.</summary>
[Bridge("storage.plan")] public sealed record StoragePlanRequest(string Action, IReadOnlyList<string> Keys, IReadOnlyList<string> Include) : IJobRequest<StoragePlanView>;
[Bridge("storage.apply", Write = true)] public sealed record StorageApplyRequest(string Action, IReadOnlyList<string> Keys, IReadOnlyList<string> Include) : IJobRequest<StorageApplyView>;
/// <summary><paramref name="Action"/>: restore or delete-archive, on one row of the Archived list.</summary>
[Bridge("storage.archived.plan")] public sealed record StorageArchivedPlanRequest(string Action, string Source, string Key, string ArchivedAt) : IJobRequest<StoragePlanView>;
[Bridge("storage.archived.apply", Write = true)] public sealed record StorageArchivedApplyRequest(string Action, string Source, string Key, string ArchivedAt) : IJobRequest<StorageApplyView>;
[Bridge("storage.summary.open")] public sealed record StorageSummaryOpenRequest(string Source, string Key, string ArchivedAt) : IRequest<StorageSummaryOpened>;

/// <summary>Kind: local, drive or null when none is chosen. Drive: Drive sync is set up, so it may be chosen.</summary>
public sealed record StorageTargetOptions(string? Kind, string Path, bool Drive);

/// <summary>Note: for clear, what the row frees; "" for the other actions.</summary>
public sealed record StorageActionItem(string Key, string Title, string Note);
public sealed record StorageBlockedItem(string Key, string Title, string Reason);

/// <summary>The confirmation. NeedsTarget: choose where archives go first. No <paramref name="Rows"/>: nothing can be done.</summary>
public sealed record StoragePlanView(IReadOnlyList<StorageActionItem> Rows, IReadOnlyList<StorageBlockedItem> Blocked,
    string Title, string Text, string Ok, bool NeedsTarget);

/// <summary>Status: done, skipped or failed.</summary>
public sealed record StorageResultItem(string Key, string Title, string Status, string Reason);
public sealed record StorageApplyView(IReadOnlyList<StorageResultItem> Results, bool Cancelled);
public sealed record StorageSummaryOpened(bool Opened);

/// <summary>Where archives are written now.</summary>
public sealed record StorageStore(IArchiveStore Store, string MachineId, string Kind);

/// <summary>What the Storage writes work with; tests hand in temp folders and doubles for everything outside them.</summary>
public sealed record StorageWriteContext(
    Func<StorageRoots> Roots, string CachePath, string WorkDir, SettingsStore Settings,
    Func<StorageMachine> Machine, Func<StorageRunning> Running, Func<StorageStore?> Target,
    Func<IEnumerable<StorageArchiveList>> Archives, Func<bool> DriveReady,
    Func<IReadOnlyList<string>> Tools, SummaryRunner Summarize,
    Func<string, IReadOnlyDictionary<string, string>> PathMap, Action<string> Open)
{
    /// <summary>What Clear asks codex.exe to do, for a chat whose files it does not edit itself.</summary>
    public Func<ICodexReset?> CodexReset { get; init; } = () => null;

    public HeldScan Held { get; init; } = new();
}

/// <summary>
/// Archive, delete, trim, summarize and restore. A plan only reads. Apply looks at the picked sessions again, asks which apps
/// run now and lets Core check each session with StorageGuard before it touches it.
/// </summary>
public static class StorageWriteEndpoints
{
    public static void Register(Dispatcher calls) => Register(calls, Here);

    public static void Register(Dispatcher calls, Func<StorageWriteContext> context)
    {
        calls.Handle<StorageTargetOptionsRequest, StorageTargetOptions>(_ => Task.Run(() => Options(context())));
        calls.Handle<StorageTargetSetRequest, StorageTargetView>(r => Run(() => SetTarget(context(), r)));
        calls.HandleJob<StoragePlanRequest, StoragePlanView>((r, _, cancel) => Run(() => Plan(context(), r, cancel)));
        calls.HandleJob<StorageApplyRequest, StorageApplyView>((r, progress, cancel) => Run(() => Apply(context(), r, progress, cancel)));
        calls.HandleJob<StorageArchivedPlanRequest, StoragePlanView>((r, _, _) => Run(() => ArchivedPlan(context(), r)));
        calls.HandleJob<StorageArchivedApplyRequest, StorageApplyView>((r, progress, cancel) => Run(() => ArchivedApply(context(), r, progress, cancel)));
        calls.Handle<StorageSummaryOpenRequest, StorageSummaryOpened>(r => Run(() => OpenSummary(context(), r)));
    }

    // what the user can put right is not a bug of the app
    private static Task<T> Run<T>(Func<T> work) => Task.Run(() =>
    {
        try { return work(); }
        catch (Exception ex) when (ex is StorageException or SyncException) { throw new BridgeException(BridgeError.Invalid, ex.Message); }
    });

    // ---- the archive target ------------------------------------------------------------------------------------------------

    private static StorageTargetOptions Options(StorageWriteContext c)
    {
        var target = ArchiveTargetSetting.Get(c.Settings);
        return new(target?.Kind, target?.Path ?? "", c.DriveReady());
    }

    private static StorageTargetView SetTarget(StorageWriteContext c, StorageTargetSetRequest r)
    {
        if (r.Kind == "drive" && !c.DriveReady()) throw new StorageException("Set up Drive sync first.");
        ArchiveTargetSetting.Set(c.Settings, r.Kind, r.Path.Trim());
        return new(r.Kind == "drive" ? "Google Drive (encrypted)" : ArchiveTargetSetting.Get(c.Settings)?.Path);
    }

    // ---- the live sessions -------------------------------------------------------------------------------------------------

    private sealed record Picked(IReadOnlyList<StorageSession> Sessions, IReadOnlyList<StorageRefusal> Refused, IReadOnlyList<string> Gone, bool Stopped);

    // UI-39: from the held scan, never a new walk of every folder. As in the PowerShell app, which acted on its scan; unlike
    // it, the picked sessions and what the profile records say of them are looked at again, and a difference refuses the row.
    private static Picked Pick(StorageWriteContext c, IReadOnlyList<string> keys, CancellationToken cancel)
    {
        var held = c.Held.Last ?? throw new StorageException("Scan first.");
        var now = StorageInventory.Recheck(c.Roots(), held, keys, ScanCache.Load(c.CachePath), cancel);
        var known = now.Sessions.Select(s => s.Key).Concat(now.Refused.Select(r => r.Session.Key));
        return new(now.Sessions, now.Refused, keys.Except(known).ToList(), held.Cancelled);
    }

    private static bool InPlace(StorageSession s) => s.Harness is "claude" or "codex" && !s.Is.Subagent;

    // why this action cannot be done to this session, or "" when it can (Get-StorageActionBlock)
    private static string Block(StorageSession s, string action, string? targetKind, bool tool, StorageClearer clearer)
    {
        if (s.Is.DbUnreadable) return "The database of this profile could not be read, so what belongs to this session is not known.";
        // each of these archives first, and an archive of such a chat holds nothing: removing it would take the only copy
        if (action is "archive" or "trim" or "summarize")
            try
            {
                if (clearer.CacheOnly(s)) return "Only Codex's cache holds this chat; it cannot be archived. Use Clear or Delete.";
            }
            catch (IOException ex) { return ex.Message; }
        if (action == "trim")
        {
            if (s.Harness == "antigravity" || !s.Is.Trimmable || s.Is.HasZst) return "This session cannot be trimmed.";
            if (targetKind == "drive" && !InPlace(s)) return "A read-only trim copy cannot be stored on Drive. Choose a local archive folder with Change…";
        }
        if (action == "summarize")
        {
            if (!tool) return "Summarize needs the claude or codex command line tool.";
            if (targetKind == "drive") return "A summary cannot be stored on Drive. Choose a local archive folder with Change…";
        }
        return "";
    }

    private static StoragePlanView Plan(StorageWriteContext c, StoragePlanRequest r, CancellationToken cancel)
    {
        if (r.Action is not ("archive" or "delete" or "trim" or "summarize" or "clear")) throw new StorageException("unknown action");
        var picked = Pick(c, r.Keys, cancel);
        var sessions = picked.Sessions;
        var target = ArchiveTargetSetting.Get(c.Settings);
        var options = new StorageGuardOptions(c.Running(), IncludeRecent: r.Include);
        var machine = c.Machine();
        var tools = r.Action == "summarize" ? c.Tools() : [];
        var clearer = new StorageClearer(c.Roots(), machine);
        var cleared = new Dictionary<string, ClearPreview>(StringComparer.Ordinal);
        var safe = new List<StorageSession>();
        var blocked = new List<StorageBlockedItem>();
        // rows Delete removes for good, because only Codex's cache has them
        var cacheOnly = 0;
        foreach (var s in sessions)
        {
            var why = Block(s, r.Action, target?.Kind, tools.Count > 0, clearer);
            if (why.Length == 0 && r.Action == "clear") why = (cleared[s.Key] = clearer.Preview(s, options)).Refusal;
            else if (why.Length == 0 && StorageGuard.Check(s, options, machine) is { Safe: false } unsafely) why = unsafely.Reason;
            if (why.Length == 0 && r.Action == "delete")
                try { if (clearer.CacheOnly(s)) cacheOnly++; }
                catch (IOException ex) { why = ex.Message; }
            if (why.Length > 0) blocked.Add(new(s.Key, s.Title, why));
            else safe.Add(s);
        }
        blocked.AddRange(picked.Refused.Select(x => new StorageBlockedItem(x.Session.Key, x.Session.Title, x.Reason)));
        blocked.AddRange(picked.Gone.Select(k => new StorageBlockedItem(k, k, StorageInventory.NoLongerThere)));
        var (title, ok, text) = r.Action == "clear" ? ConfirmClear(safe, safe.Select(s => cleared[s.Key]).ToList()) : Confirm(c, r.Action, safe, tools, target);
        if (cacheOnly > 0)
            text += $"\n\n{cacheOnly} of them exist{(cacheOnly == 1 ? "s" : "")} only in Codex's cache: " +
                    "they are deleted for good and do not go to the Recycle Bin.";
        if (picked.Stopped && safe.Count > 0) text += "\n\nThe sizes come from a scan that was stopped.";
        // for clear the page lists the rows itself, the refused ones included
        if (blocked.Count > 0 && r.Action != "clear")
            text += "\n\nLeft out:\n" + string.Join('\n', blocked.Take(8).Select(b => $"- {b.Title}: {b.Reason}")) +
                    (blocked.Count > 8 ? $"\n- and {blocked.Count - 8} more" : "");
        var rows = safe.Select(s => new StorageActionItem(s.Key, s.Title,
            !cleared.TryGetValue(s.Key, out var p) ? "" : p.FreesNoSpace ? "frees no space" : Size(p.Bytes))).ToList();
        return new(rows, blocked, title, text, ok, r.Action is not ("delete" or "clear") && target is null && safe.Count > 0);
    }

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
        return ("Clear chats", "Clear", text + EarlierStay(sessions));
    }

    // Get-StorageConfirmContent
    private static (string Title, string Ok, string Text) Confirm(StorageWriteContext c, string action, List<StorageSession> rows,
        IReadOnlyList<string> tools, ArchiveTargetSetting? target)
    {
        var n = Count(rows);
        var names = rows.SelectMany(s => s.Profiles).Select(p => p.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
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
                text = $"Delete {n}?\n\n{profiles}\n\nRecoverable from the Recycle Bin until it is emptied. If Windows would delete a file for good " +
                       "instead (a drive without a Recycle Bin, or a file too large for it), that session is refused and nothing is deleted.";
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
        if (action is "trim" or "summarize") text += EarlierStay(rows);
        return (title, ok, text);
    }

    private static StorageApplyView Apply(StorageWriteContext c, StorageApplyRequest r, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        if (r.Action is not ("archive" or "delete" or "trim" or "summarize" or "clear")) throw new StorageException("unknown action");
        var picked = Pick(c, r.Keys, cancel);
        var target = r.Action is "delete" or "clear" ? null : c.Target() ?? throw new StorageException("Choose where archives go first.");
        var tools = r.Action == "summarize" ? c.Tools() : [];
        var results = new List<StorageResultItem>();
        var sessions = new List<StorageSession>();
        var gate = new StorageClearer(c.Roots(), c.Machine());
        foreach (var s in picked.Sessions)
        {
            if (Block(s, r.Action, target?.Kind, tools.Count > 0, gate) is { Length: > 0 } why) results.Add(new(s.Key, s.Title, "skipped", why));
            else sessions.Add(s);
        }
        results.AddRange(picked.Refused.Select(x => new StorageResultItem(x.Session.Key, x.Session.Title, "skipped", x.Reason)));
        results.AddRange(picked.Gone.Select(k => new StorageResultItem(k, k, "skipped", StorageInventory.NoLongerThere)));

        var titles = sessions.ToDictionary(s => s.Key, s => s.Title);
        StorageResultItem Item(string key, bool ok, bool skipped, string reason, IReadOnlyList<string> warnings) =>
            new(key, titles.GetValueOrDefault(key, key), ok ? "done" : skipped ? "skipped" : "failed",
                string.Join(' ', new[] { reason }.Concat(warnings).Where(t => t.Length > 0)));

        // asked here, after the confirmation: the box may have been open for minutes
        var machine = c.Machine();
        var options = new StorageGuardOptions(c.Running(), IncludeRecent: r.Include);
        try
        {
            switch (r.Action)
            {
                case "archive":
                    results.AddRange(new StorageArchiver(c.Roots(), machine, c.WorkDir)
                        .Archive(sessions, target!.Store, target.MachineId, options, progress: progress, cancel: cancel)
                        .Select(x => Item(x.Key, x.Ok, x.Skipped, x.Reason, x.Warnings)));
                    break;
                case "delete":
                    results.AddRange(new StorageArchiver(c.Roots(), machine, c.WorkDir).Delete(sessions, options, progress, cancel)
                        .Select(x => Item(x.Key, x.Ok, x.Skipped, x.Reason, x.Warnings)));
                    break;
                case "clear":
                    results.AddRange(new StorageClearer(c.Roots(), machine, c.CodexReset()).Clear(sessions, options, progress, cancel)
                        .Select(x => Item(x.Key, x.Ok, x.Skipped, x.Reason, x.Warnings)));
                    break;
                case "trim":
                    results.AddRange(new StorageTrimmer(machine, c.WorkDir)
                        .Trim(sessions, target!.Store, target.MachineId, inPlace: true, options, progress, cancel)
                        .Select(x => Item(x.Key, x.Ok, x.Skipped, x.Reason, x.Warnings)));
                    break;
                default:
                    results.AddRange(new StorageSummarizer(machine, c.WorkDir, tools, c.Summarize)
                        .Summarize(sessions, target!.Store, target.MachineId, confirmed: true, options, progress, cancel)
                        .Select(x => Item(x.Key, x.Ok, x.Skipped, x.Reason, x.Warnings)));
                    break;
            }
        }
        finally { (machine.CodexRpc?.Target as IDisposable)?.Dispose(); }
        Follow(c, r.Action, results.Where(x => x.Status == "done").Select(x => x.Key).ToList());
        return new(results, cancel.IsCancellationRequested);
    }

    // what we changed ourselves is not a change to refuse next time; a refused row waits for the user's Scan
    private static void Follow(StorageWriteContext c, string action, List<string> done)
    {
        if (action is "archive" or "delete") c.Held.Change(scan => StorageInventory.Remove(scan, done));
        else c.Held.Change(scan => StorageInventory.Remeasure(c.Roots(), scan, done));
    }

    // ---- the archives ------------------------------------------------------------------------------------------------------

    private static (StorageArchiveList List, ArchiveRow Row) Find(StorageWriteContext c, string source, string key, string archivedAt)
    {
        foreach (var list in c.Archives())
        {
            IReadOnlyList<ArchiveRow> rows;
            try { rows = list.Rows(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (rows.FirstOrDefault(r => r.Key == key && r.ArchivedAt == archivedAt && list.Source(r) == source) is { } row) return (list, row);
        }
        throw new StorageException("That archive is no longer there.");
    }

    // only the machine that owns a Drive archive deletes it
    private static bool Own(StorageArchiveList list, ArchiveRow row) => list.Source(row) is "local" or "drive";

    private static StoragePlanView ArchivedPlan(StorageWriteContext c, StorageArchivedPlanRequest r)
    {
        var (list, row) = Find(c, r.Source, r.Key, r.ArchivedAt);
        var title = row.Title.Length > 0 ? row.Title : row.Key;
        var items = new[] { new StorageActionItem(row.Key, title, "") };
        var n = $"1 session ({Size(row.Bytes)})";
        if (r.Action == "restore")
            return new(items, [], "Restore sessions",
                $"Restore {n} to where they were?\n\nA file that already exists and differs is renamed to .bak first. Close the apps of the profiles involved before you restore.",
                "Restore", false);
        if (r.Action != "delete-archive") throw new StorageException("unknown action");
        return Own(list, row)
            ? new(items, [], "Delete archive", $"Delete the archive of {n} for good?\n\nThis cannot be undone: the archive is not sent to the Recycle Bin.", "Delete archive", false)
            : new([], [new(row.Key, title, "Only the machine that owns this archive deletes it.")], "Delete archive",
                "Only the machine that owns this archive deletes it.", "Delete archive", false);
    }

    private static StorageApplyView ArchivedApply(StorageWriteContext c, StorageArchivedApplyRequest r, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        var (list, row) = Find(c, r.Source, r.Key, r.ArchivedAt);
        var title = row.Title.Length > 0 ? row.Title : row.Key;
        var store = list.Store?.Invoke() ?? throw new StorageException("That archive cannot be reached.");
        if (r.Action == "delete-archive")
        {
            if (!Own(list, row)) throw new StorageException("Only the machine that owns this archive deletes it.");
            switch (store)
            {
                case DriveArchiveStore drive:
                    drive.Remove(row);
                    break;
                default:
                    var zip = ZipOf(c, row);
                    // the row first, so the index never points at a file that is gone
                    store.Forget(new ArchiveManifest(row.ArchiveId, row.Key, row.Harness, "", null, [], new JsonObject()), row);
                    File.Delete(zip);
                    break;
            }
            return new([new(row.Key, title, "done", "")], false);
        }
        if (r.Action != "restore") throw new StorageException("unknown action");
        var map = row.DrivePath is { Length: > 0 } && r.Source != "drive" ? c.PathMap(row.MachineId) : null;
        var machine = c.Machine();
        try
        {
            var results = new StorageRestore(c.Roots(), machine)
                .Restore([new RestoreEntry(row.Key, row)], store, c.Running(), map, progress, cancel)
                .Select(x => new StorageResultItem(x.Key, title, x.Ok ? "done" : "failed",
                    string.Join(' ', new[] { x.Reason }.Concat(x.Warnings).Where(t => t.Length > 0))))
                .ToList();
            return new(results, cancel.IsCancellationRequested);
        }
        finally { (machine.CodexRpc?.Target as IDisposable)?.Dispose(); }
    }

    private static string ZipOf(StorageWriteContext c, ArchiveRow row)
    {
        var folder = ArchiveTargetSetting.Get(c.Settings) is { Kind: "local" } target ? target.Path
            : throw new StorageException("The local archive folder is not set.");
        var zip = Path.Combine(folder, row.Entry.Replace('/', '\\'));
        return StorageGuard.PathAllowed(zip, [folder]) ? zip : throw new StorageException("The index row points outside the archive folder.");
    }

    private static StorageSummaryOpened OpenSummary(StorageWriteContext c, StorageSummaryOpenRequest r)
    {
        if (r.Source != "local") return new(false);
        var (_, row) = Find(c, r.Source, r.Key, r.ArchivedAt);
        var summary = Regex.Replace(ZipOf(c, row), @"\.harchive\.zip$", ".summary.md");
        // the name ends in .summary.md, or the shell would be handed the zip
        if (!summary.EndsWith(".summary.md", StringComparison.OrdinalIgnoreCase) || !File.Exists(summary)) return new(false);
        c.Open(summary);
        return new(true);
    }

    // ---- this computer -----------------------------------------------------------------------------------------------------

    private static StorageWriteContext Here()
    {
        var folders = InstallFolders.Current();
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var home = Path.Combine(folders.LocalAppData, "ClaudeProfiles", ".switcher");
        var settings = new SettingsStore(Path.Combine(folders.LocalAppData, "ClaudeProfiles", "settings.json"));
        var sync = new SyncSettings(settings, new DriveFsSystem());
        var read = StorageEndpoints.Here();
        var installed = new Lazy<IReadOnlyDictionary<string, string>>(() => StorageSummarizer.FindTools());

        // the sync folder and its saved key, or null when sync is not set up here
        (string Root, SyncStore Store, byte[] Key)? Drive()
        {
            var root = sync.Root().Path;
            if (root is null || !File.Exists(Path.Combine(root, "sync.json"))) return null;
            var store = new SyncStore(root, sync, home);
            return store.ReadKdf() is { } kdf && SyncKeyCache.Get(kdf, Path.Combine(home, "sync-key.bin")) is { } key ? (root, store, key) : null;
        }

        StorageStore? Target()
        {
            var setting = ArchiveTargetSetting.Get(settings);
            if (setting is null) return null;
            var id = sync.Machine().Id;
            if (setting.Kind == "local") return new(new LocalArchiveStore(setting.Path, id), id, "local");
            var drive = Drive() ?? throw new StorageException("Drive sync is not set up on this machine.");
            return new(new DriveArchiveStore(drive.Root, id, drive.Key, drive.Store.MachineNames), id, "drive");
        }

        StorageRunning Running()
        {
            // UI-40: one query for every check below, so all of them see the same instant. Never kept: Apply asks anew.
            var processes = new ProcessSnapshot(new WmiProcessSource());
            var map = new RunningMap(processes);
            var roots = read.Roots();
            var install = new InstallDetection(new WindowsClaudeSystem(), folders).Resolve(settings, allowCache: true);
            var exe = install is null ? new Regex(@"\A(?!)") : RunningMap.DesktopExePattern(install.Exe, install.IsMsix);
            var claude = new List<string>();
            if (install is not null)
            {
                var open = map.Claude(exe, install.DefaultProfilePath, fresh: true);
                claude = roots.ClaudeProfiles.Where(p => open.ContainsKey(p.DataDir.TrimEnd('\\'))).Select(p => p.Id).ToList();
            }
            var codex = new CodexProfiles(user, settings, () => map.Codex(fresh: true), new ProfileGuard(map))
                .Get().Where(p => p.Pid is not null).Select(p => p.Id).ToList();
            // a profile that cannot be checked counts as open
            var guard = new ProfileGuard(map);
            var agy = new AgyProfiles(Path.Combine(folders.LocalAppData, "Programs"), user, settings,
                    e => map.AntigravityProfiles(e, fresh: true), _ => null)
                .Get().Where(p => !guard.TestAntigravity(p.Exe, p.UserDataDir).Idle).Select(p => p.Id).ToList();
            IReadOnlyList<string> cli;
            try { cli = ClaudeCliFolders.Find(processes, exe); }
            // not knowing blocks: '*' stands for a CLI whose folder could not be read
            catch (Exception ex) when (ex is System.Management.ManagementException or InvalidOperationException or System.Runtime.InteropServices.COMException) { cli = ["*"]; }
            return new(claude, agy, codex, cli);
        }

        string? CodexExe() => new CodexApp(new CodexProfiles(user, settings, () => new Dictionary<string, int>(),
            new ProfileGuard(new RunningMap(new WmiProcessSource()))), new WindowsCodexSystem(), _ => false).Find().CodexExe;

        StorageMachine Machine()
        {
            var rpc = new CodexRpcPool(CodexExe);
            return StorageGuard.ThisComputer(() => sync.Accounts(), rpc.Call);
        }

        return new(read.Roots, read.CachePath, Path.Combine(home, "storage-work"), settings, Machine, Running, Target, read.Archives,
            () => Drive() is not null, () => installed.Value.Keys.ToList(),
            (tool, prompt, folder, cancel) => StorageSummarizer.Cli(installed.Value)(tool, prompt, folder, cancel),
            machine => Drive() is { } d
                ? new DriveArchiveStore(d.Root, sync.Machine().Id, d.Key).PathMap(machine, sync.PathRoots())
                : new Dictionary<string, string>(),
            path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose())
        { CodexReset = () => new CodexExeReset(CodexExe), Held = HeldScan.Shared };
    }
}

/// <summary>One codex app-server per CODEX_HOME, started when first asked and stopped with the batch.</summary>
internal sealed class CodexRpcPool(Func<string?> codexExe) : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    private readonly Dictionary<string, CodexAppServer> servers = new(StringComparer.OrdinalIgnoreCase);

    public void Call(string codexHome, string method, string threadId)
    {
        if (!servers.TryGetValue(codexHome, out var server))
        {
            var exe = codexExe() ?? throw new StorageException("codex-not-found: Codex is not installed on this machine.");
            server = CodexAppServer.Start(exe, codexHome);
            servers[codexHome] = server;
            server.Call("initialize", new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "harness-switcher", ["version"] = "1" } }, Limit);
            server.Notify("initialized");
        }
        var parameters = new JsonObject { ["threadId"] = threadId };
        if (method == "thread/read") parameters["includeTurns"] = false;
        server.Call(method, parameters, Limit);
    }

    public void Dispose()
    {
        foreach (var server in servers.Values) server.Dispose();
        servers.Clear();
    }
}
