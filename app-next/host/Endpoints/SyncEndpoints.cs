using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher;

[Bridge("sync.status")] public sealed record SyncStatusRequest : IRequest<SyncStatusView>;
[Bridge("sync.setup.check")] public sealed record SyncSetupCheckRequest(int? AccountIndex, string? CustomPath) : IRequest<SyncSetupCheck>;
[Bridge("sync.setup", Write = true)]
public sealed record SyncSetupRequest(int? AccountIndex, string? CustomPath, string Passphrase, string Confirmation, bool Acknowledged)
    : IJobRequest<SyncSetupResult>;
[Bridge("sync.refresh")] public sealed record SyncRefreshRequest : IJobRequest<DriveView>;
[Bridge("sync.push.plan")] public sealed record SyncPushPlanRequest(string ProfileId, string Scope, IReadOnlyList<string> ChatIds) : IJobRequest<SyncPushView>;
[Bridge("sync.push.apply", Write = true)] public sealed record SyncPushApplyRequest(SyncPushPlan Plan) : IJobRequest<SyncResult>;
/// <summary>Null <paramref name="ChatKeys"/>: every chat on Drive.</summary>
[Bridge("sync.pull.plan")] public sealed record SyncPullPlanRequest(string ProfileId, IReadOnlyList<string>? ChatKeys) : IJobRequest<SyncPullView>;
/// <summary><paramref name="Choices"/>: chat key to handoff, push or cancel, for the chats changed on both.</summary>
[Bridge("sync.pull.apply", Write = true)]
public sealed record SyncPullApplyRequest(SyncPullPlan Plan, IReadOnlyDictionary<string, string> Choices) : IJobRequest<SyncResult>;
[Bridge("sync.roots.set", Write = true)] public sealed record SyncRootSetRequest(string Name, string Path) : IRequest<SyncStatusView>;
[Bridge("sync.roots.remove", Write = true)] public sealed record SyncRootRemoveRequest(string Name) : IRequest<SyncStatusView>;

/// <summary>A Drive account to choose by its place in the list: its token stays in the host.</summary>
public sealed record DriveChoice(int Index, string Label, bool Mounted);

/// <summary>State: none (not set up here), unavailable (the folder is not there) or ready.</summary>
public sealed record SyncStatusView(string State, string? Where, string Machine, IReadOnlyList<DriveChoice> Accounts, IReadOnlyList<PathRoot> Roots);

/// <summary>Existing: the folder already has a sync.json, so only its passphrase is asked for.</summary>
public sealed record SyncSetupCheck(bool Existing);
public sealed record SyncSetupResult(IReadOnlyList<string> Problems, bool FirstMachine);

/// <summary>
/// Status: NotHere, UpToDate, LocalNewer, DriveNewer or Diverged. ProfileId: where Pull to offers to put it first. Parent: the chat
/// key it hangs under. Project: its working folder as this machine would call it, "" for none.
/// </summary>
public sealed record DriveRow(string ChatKey, string Title, string Harness, string From, string When, double Activity, string Status, string? ProfileId,
    IReadOnlyList<DriveCopy> Copies, string? Parent, string Project);
/// <summary>A profile's own copy of that chat, for its chat list: UpToDate, LocalNewer, DriveNewer or Diverged.</summary>
public sealed record DriveCopy(string ProfileId, string ChatId, string Status);
public sealed record DriveView(IReadOnlyList<DriveRow> Rows, DateTime RefreshedAt);

/// <summary>Action: pull, push, skip or conflict.</summary>
public sealed record SyncPlanRow(string ChatKey, string Title, string Action, string Reason, string From);
/// <summary><paramref name="Plan"/> marks what is not to be sent as same; <paramref name="Conflicts"/> is for the choice.</summary>
public sealed record SyncPushView(SyncPushPlan Plan, SyncPullPlan Conflicts, IReadOnlyList<SyncPlanRow> Rows);
public sealed record SyncPullView(SyncPullPlan Plan, IReadOnlyList<SyncPlanRow> Rows);

public sealed record SyncResultRow(string ChatKey, string Status, string Reason, string? Root, string? Path, string? Prompt, bool CwdMissing);
public sealed record SyncResult(IReadOnlyList<SyncResultRow> Rows);

/// <summary>What the Drive calls work with; tests hand in temp folders and lowered key rounds.</summary>
public sealed record SyncContext(SyncService Sync, SyncSettings Settings, string SwitcherHome,
    Func<IReadOnlyList<ChatProfile>> Profiles, int Iterations = SyncCrypto.DefaultIterations);

/// <summary>The Drive page and the sync preview. Core's SyncService does the work; a passphrase is never logged.</summary>
public static class SyncEndpoints
{
    private const string Changed = "Changed on both · open it to choose";
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    public static void Register(Dispatcher calls) => Register(calls, Here);

    /// <summary>The context is asked for on each call, so that a changed install or setting is seen.</summary>
    public static void Register(Dispatcher calls, Func<SyncContext> context)
    {
        calls.Handle<SyncStatusRequest, SyncStatusView>(_ => Run(() => Status(context())));
        calls.Handle<SyncSetupCheckRequest, SyncSetupCheck>(r => Run(() => new SyncSetupCheck(Existing(context(), r.AccountIndex, r.CustomPath))));
        calls.HandleJob<SyncSetupRequest, SyncSetupResult>((r, _, _) => Run(() => Setup(context(), r)));
        calls.HandleJob<SyncRefreshRequest, DriveView>((_, _, cancel) => Run(() => Refresh(context(), cancel)));
        calls.HandleJob<SyncPushPlanRequest, SyncPushView>((r, _, cancel) => Run(() => PushPlan(context(), r, cancel)));
        calls.HandleJob<SyncPushApplyRequest, SyncResult>((r, _, cancel) => Run(() => new SyncResult(
            context().Sync.PushApply(r.Plan, cancel).Select(x => new SyncResultRow(x.ChatKey, x.Status, x.Reason, null, null, null, false)).ToList())));
        calls.HandleJob<SyncPullPlanRequest, SyncPullView>((r, _, cancel) => Run(() => PullPlan(context(), r, cancel)));
        calls.HandleJob<SyncPullApplyRequest, SyncResult>((r, _, cancel) => Run(() => PullApply(context(), r, cancel)));
        calls.Handle<SyncRootSetRequest, SyncStatusView>(r => Run(() =>
        {
            var c = context();
            c.Settings.SetPathRoot(r.Name, r.Path);
            return Status(c);
        }));
        calls.Handle<SyncRootRemoveRequest, SyncStatusView>(r => Run(() => RemoveRoot(context(), r.Name)));
    }

    // what the user can put right (no folder, wrong passphrase, a bad name) is not a bug of the app
    private static Task<T> Run<T>(Func<T> work) => Task.Run(() =>
    {
        try { return work(); }
        catch (Exception ex) when (ex is SyncException or ArgumentException) { throw new BridgeException(BridgeError.Invalid, ex.Message); }
    });

    private static SyncContext Here()
    {
        var folders = InstallFolders.Current();
        var store = new SettingsStore(System.IO.Path.Combine(folders.LocalAppData, "ClaudeProfiles", "settings.json"));
        var install = new InstallDetection(new WindowsClaudeSystem(), folders).Resolve(store, allowCache: true)
            ?? throw new BridgeException(BridgeError.Invalid, "Could not find the Claude desktop app on this computer.");
        var home = System.IO.Path.Combine(folders.LocalAppData, "ClaudeProfiles", ".switcher");
        var paths = new ProfilePaths(folders.LocalAppData, install.DefaultProfilePath, install.IsMsix);
        var list = new ProfilesList(paths, store, () => new Dictionary<string, int>());
        var processes = new WmiProcessSource();
        var state = new ProfileState(new ProfileGuard(new RunningMap(processes)),
            RunningMap.DesktopExePattern(install.Exe, install.IsMsix), paths.DefaultProfilePath, new GracefulQuit(processes));
        var claudeHome = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        var settings = new SyncSettings(store, new DriveFsSystem());
        IReadOnlyList<ChatProfile> Profiles() => ChatProfile.From(list, paths);
        var sync = new SyncService(settings, home, Profiles, claudeHome, new SafeWriter(home), state, message => Console.WriteLine($"sync: {message}"));
        return new SyncContext(sync, settings, home, Profiles);
    }

    // ---- setup ------------------------------------------------------------------------------------------------------------

    private static SyncStatusView Status(SyncContext c)
    {
        var root = c.Settings.Root();
        var ready = root.Path is not null && File.Exists(System.IO.Path.Combine(root.Path, "sync.json")) &&
            File.Exists(System.IO.Path.Combine(c.SwitcherHome, "sync-key.bin"));
        var state = ready ? "ready" : root.Reason is "custom-missing" or "token-not-mounted" ? "unavailable" : "none";
        var token = c.Settings.Text("DriveAccountToken");
        var accounts = c.Settings.Accounts();
        var account = accounts.FirstOrDefault(a => Same.Equals(a.Token, token));
        var where = c.Settings.Text("CustomPath") is { Length: > 0 } custom ? custom
            : token.Length == 0 ? null
            : $"Google Drive: {account?.Label ?? "account not mounted"} · Folder: {(c.Settings.Text("Folder") is { Length: > 0 } f ? f : "HarnessSync")}";
        return new SyncStatusView(state, where, Environment.MachineName,
            accounts.Select((a, i) => new DriveChoice(i, a.Label.Length > 0 ? a.Label : a.MountPoint, a.MyDrive is not null)).ToList(),
            c.Settings.PathRoots().Select(r => new PathRoot(r.Key, r.Value)).OrderBy(r => r.Name, Same).ToList());
    }

    private static DriveAccount? Account(SyncContext c, int? index)
    {
        if (index is not { } i) return null;
        var accounts = c.Settings.Accounts();
        return i >= 0 && i < accounts.Count ? accounts[i] : throw new SyncException("That Drive account is no longer there.");
    }

    private static bool Existing(SyncContext c, int? accountIndex, string? customPath)
    {
        var folder = Account(c, accountIndex) is { MyDrive: { } myDrive }
            ? System.IO.Path.Combine(myDrive, c.Settings.Text("Folder") is { Length: > 0 } f ? f : "HarnessSync")
            : customPath;
        return SyncSettings.IsAbsolutePath(folder) && File.Exists(System.IO.Path.Combine(folder!, "sync.json"));
    }

    private static SyncSetupResult Setup(SyncContext c, SyncSetupRequest r)
    {
        var existing = Existing(c, r.AccountIndex, r.CustomPath);
        var problems = SyncService.SetupProblems(r.Passphrase, r.Confirmation, r.Acknowledged, existing);
        if (problems.Count > 0) return new SyncSetupResult(problems, false);
        var made = c.Sync.Setup(Account(c, r.AccountIndex)?.Token, r.CustomPath, r.Passphrase, c.Iterations,
            Math.Min(c.Iterations, SyncCrypto.DefaultIterations));
        return new SyncSetupResult([], made.FirstMachine);
    }

    private static SyncStatusView RemoveRoot(SyncContext c, string name)
    {
        var left = c.Settings.PathRoots().Where(r => !Same.Equals(r.Key, name));
        c.Settings.Set("PathRoots", new JsonObject(left.Select(r => KeyValuePair.Create<string, JsonNode?>(r.Key, r.Value))));
        return Status(c);
    }

    // ---- what Drive holds ---------------------------------------------------------------------------------------------------

    // every chat of Drive, where it stands against the chats of this machine's profiles
    private static List<DriveRow> Rows(SyncContext c, CancellationToken ct)
    {
        var (store, key) = c.Sync.Session();
        var synced = store.State();
        var entries = synced.ToDictionary(e => e.Key, e => new SyncEntry(e.Value.LastBundleId, e.Value.ProfileId, e.Value.LocalActivityAtSync), Same);
        var chats = c.Profiles().SelectMany(p => ClaudeChats.List(p.SessionRoot, p.Id, ct: ct)).ToLookup(x => x.ChatId, Same);
        var origins = new SyncOrigins(c.SwitcherHome);
        var roots = c.Settings.PathRoots();
        var catalogued = store.Catalog(key);
        // one spelling for a chat key and for a folder, so that the page can compare them as they are
        var keys = catalogued.ToDictionary(x => x.Row.ChatKey, x => x.Row.ChatKey, Same);
        var folders = new Dictionary<string, string>(Same);
        string Project(CwdRef? cwd)
        {
            if (cwd is null) return "";
            // a root this machine does not have still groups the chats of that root together
            var path = CwdRefs.Resolve(cwd, roots) ?? (string.IsNullOrEmpty(cwd.Root) ? "" : $@"{cwd.Root}\{cwd.Relative}");
            var project = ChatTree.ProjectKey(path);
            return folders.TryAdd(project, project) ? project : folders[project];
        }
        return catalogued.Select(item =>
        {
            var row = item.Row;
            var last = synced.GetValueOrDefault(row.ChatKey);
            var id = last?.LocalChatId is { Length: > 0 } known ? known : row.ChatKey[(row.ChatKey.IndexOf(':') + 1)..];
            var local = !row.Harness.Equals("claude", StringComparison.OrdinalIgnoreCase) ? null
                : chats[id].OrderByDescending(x => Same.Equals(x.ProfileId, last?.ProfileId)).ThenByDescending(x => x.Activity).FirstOrDefault();
            var catalog = new CatalogRow(row.ChatKey, row.BundleId, row.LastActivityAt, item.MachineName);
            var index = ChatStatuses.Index([catalog]);
            string StatusOf(ListedChat? copy)
            {
                var status = ChatStatuses.OfCatalogRow(catalog, copy, entries);
                // the same bundle as at the last sync, but the chat has moved on since
                return status == "UpToDate" && ChatStatuses.Of(copy!, "claude", index, entries).Sync == "LocalNewer" ? "LocalNewer" : status;
            }
            var copies = !row.Harness.Equals("claude", StringComparison.OrdinalIgnoreCase) ? []
                : chats[id].Select(x => new DriveCopy(x.ProfileId, x.ChatId, StatusOf(x))).ToList();
            // a line pushed before parent and folder were written: this computer's own copy of the chat knows them
            var old = item.Cwd is null && row.ParentChatKey is null ? local : null;
            var above = old is null ? "" : ChatTree.ParentId(old);
            var parent = row.ParentChatKey ?? (above.Length == 0 ? null
                : synced.FirstOrDefault(s => Same.Equals(s.Value.LocalChatId, above)).Key ?? $"{row.Harness}:{above}");
            var cwd = item.Cwd ?? (old?.Cwd is { Length: > 0 } folder ? CwdRefs.From(folder, roots) : null);
            var from = origins.Get(row.ChatKey) is { } o && Same.Equals(o.BundleId, row.BundleId) && o.ProfileLabel.Length > 0
                ? $"{item.MachineName} · {o.ProfileLabel}" : item.MachineName;
            return new DriveRow(row.ChatKey, item.Title, row.Harness, from, ChatStatuses.FormatWhen(row.LastActivityAt, DateTime.Now),
                row.LastActivityAt, StatusOf(local), local?.ProfileId ?? last?.ProfileId, copies,
                parent is null ? null : keys.GetValueOrDefault(parent, parent), Project(cwd));
        }).ToList();
    }

    private static DriveView Refresh(SyncContext c, CancellationToken ct) => new(Rows(c, ct), DateTime.UtcNow);

    private static SyncPullView PullPlan(SyncContext c, SyncPullPlanRequest r, CancellationToken ct)
    {
        var drive = Rows(c, ct).ToDictionary(x => x.ChatKey, Same);
        var plan = c.Sync.PullPlan(r.ProfileId, r.ChatKeys ?? drive.Keys.ToList(), ct);
        var rows = plan.Rows.Select(x =>
        {
            var (action, reason) = x.Action switch
            {
                "new" => ("pull", "Not on this machine"),
                "update" => ("pull", "Newer on Drive"),
                "diverged" => ("conflict", Changed),
                _ => ("skip", "Up to date"),
            };
            return new SyncPlanRow(x.ChatKey, x.Title, action, reason, drive.GetValueOrDefault(x.ChatKey)?.From ?? x.MachineName);
        });
        var order = new[] { "pull", "conflict", "skip" };
        return new SyncPullView(plan, rows.OrderBy(x => Array.IndexOf(order, x.Action)).ToList());
    }

    private static SyncPushView PushPlan(SyncContext c, SyncPushPlanRequest r, CancellationToken ct)
    {
        var plan = c.Sync.PushPlan(r.ProfileId, r.Scope, r.ChatIds, ct);
        var drive = Rows(c, ct).ToDictionary(x => x.ChatKey, Same);
        var profile = c.Profiles().First(p => Same.Equals(p.Id, r.ProfileId));
        var from = $"{Environment.MachineName} · {profile.Name}";
        // a chat that moved here and on Drive since the last sync, as the pull sees it for this profile
        var diverged = c.Sync.PullPlan(r.ProfileId, plan.Rows.Select(x => x.ChatKey).ToList(), ct);
        var conflicts = diverged.Rows.Where(x => x.Action == "diverged").ToList();
        var blocked = conflicts.Select(x => x.ChatKey).ToHashSet(Same);
        var rows = plan.Rows.Select(item =>
        {
            var there = drive.GetValueOrDefault(item.ChatKey);
            var (action, reason) = blocked.Contains(item.ChatKey) ? ("conflict", Changed)
                : there?.Status == "DriveNewer" ? ("skip", "Newer on Drive · pull first")
                : item.Action != "push" ? ("skip", "Up to date")
                : ("push", there is null ? "Not on Drive yet" : "Newer here");
            return new SyncPlanRow(item.ChatKey, item.Title, action, reason, from);
        }).ToList();
        var send = rows.Where(x => x.Action == "push").Select(x => x.ChatKey).ToHashSet(Same);
        var items = plan.Rows.Select(x => send.Contains(x.ChatKey) ? x : x with { Action = "same", RetentionDeletes = [] }).ToList();
        var order = new[] { "push", "conflict", "skip" };
        return new SyncPushView(plan with { Rows = items }, diverged with { Rows = conflicts },
            rows.OrderBy(x => Array.IndexOf(order, x.Action)).ToList());
    }

    private static SyncResult PullApply(SyncContext c, SyncPullApplyRequest r, CancellationToken ct)
    {
        // without a choice Core brings theirs in as a new chat: here no choice means leave it
        var choices = new Dictionary<string, string>(r.Choices, Same);
        foreach (var row in r.Plan.Rows.Where(x => x.Action == "diverged")) choices.TryAdd(row.ChatKey, "cancel");
        return new SyncResult(c.Sync.PullApply(r.Plan, choices, ct)
            .Select(x => new SyncResultRow(x.ChatKey, x.Status, x.Reason, x.Root, x.Path, x.Prompt, x.CwdMissing)).ToList());
    }
}
