using System.Collections.Concurrent;
using Switcher.Core;

namespace Switcher;

[Bridge("agy.profiles")] public sealed record AgyProfilesRequest : IRequest<HarnessProfilesResult>;
[Bridge("agy.launch", Write = true)] public sealed record AgyLaunchRequest(string ProfileId) : IRequest<ProfileRunResult>;
[Bridge("agy.addAccount", Write = true)] public sealed record AgyAddAccountRequest(string Name) : IRequest<ProfileRunResult>;
[Bridge("agy.rename", Write = true)] public sealed record AgyRenameRequest(string ProfileId, string Name) : IRequest<ProfileWriteResult>;
[Bridge("agy.remove", Write = true)] public sealed record AgyRemoveRequest(string ProfileId) : IRequest<ProfileWriteResult>;
[Bridge("agy.shortcuts", Write = true)] public sealed record AgyShortcutsRequest(string ProfileId) : IRequest<ProfileWriteResult>;
// read only: what the last "Refresh quota" kept, with every group of models
[Bridge("agy.quota")] public sealed record AgyQuotaRequest(string ProfileId) : IRequest<AgyQuotaResult>;
public sealed record AgyQuotaResult(string? CapturedAt, IReadOnlyList<AgyUsageGroup> Groups);
[Bridge("agyChats.list")] public sealed record AgyChatsListRequest(string ProfileId) : IRequest<ChatsListResult>;
[Bridge("agyChats.refresh")] public sealed record AgyChatsRefreshRequest(string ProfileId) : IJobRequest<ChatsListResult>;
[Bridge("agyChats.sizes")] public sealed record AgyChatsSizesRequest(string ProfileId) : IRequest<ChatSizesResult>;

/// <summary>What the Antigravity methods work with. Tests give temp folders and doubles, so no test starts Antigravity.</summary>
public sealed record AgyServices(
    AgyProfiles Profiles, AgyApp App, ProfileGuard Guard, LauncherCommand Launcher, IReadOnlyList<string> ShortcutFolders, AgyUsage Usage,
    string AppData = "")
{
    /// <summary>
    /// Made anew for each call: the process map is a cache and not shared between threads. Asks Windows again whenever the
    /// last answer is old, so it fits a job that goes on for a while (the chat transfer).
    /// </summary>
    public static AgyServices Windows()
    {
        var live = new WmiProcessSource();
        var map = new RunningMap(live);
        return Over(exe => map.AntigravityProfiles(exe), new ProfileGuard(map));
    }

    /// <summary>For one request of the page, and dropped with it: the list takes both apps from one query (UI-41).</summary>
    public static AgyServices ForRequest()
    {
        var (list, guard) = ProcessChecks(new WmiProcessSource());
        return Over(list, guard);
    }

    /// <summary>The list reads one snapshot, taken on first use; the guard, asked right before a write, never does.</summary>
    public static (Func<string, AgyRunning> List, ProfileGuard Guard) ProcessChecks(IProcessSource live)
    {
        var seen = new RunningMap(new ProcessSnapshot(live));
        return (exe => seen.AntigravityProfiles(exe), new ProfileGuard(new RunningMap(live)));
    }

    private static AgyServices Over(Func<string, AgyRunning> running, ProfileGuard guard)
    {
        var folders = InstallFolders.Current();
        var root = Path.Combine(folders.LocalAppData, "ClaudeProfiles");
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? Cli() => AgyUsage.FindCli(Environment.GetEnvironmentVariable("PATH"), folders.LocalAppData, user);
        var profiles = new AgyProfiles(Path.Combine(folders.LocalAppData, "Programs"), user,
            new SettingsStore(Path.Combine(root, "settings.json")), running, cli: Cli);
        var app = new AgyApp(profiles, new WindowsAgySystem(new WindowsClaudeShell().ShowWindow), guard);
        return new AgyServices(profiles, app, guard, ProfileMachine.HostCommand(Path.Combine(root, ".switcher")),
            ProfileShortcuts.UserDirectories(), new AgyUsage(Cli, AgyUsage.Run, Path.Combine(root, ".switcher", "agy-quota")),
            folders.AppData);
    }
}

/// <summary>
/// The Antigravity page: the apps, the agy CLI and added accounts with their run state, their chats and launch, add, rename, remove and
/// shortcuts, and the quota last read. No account switch. Whatever writes or launches is refused while the old switcher runs.
/// </summary>
public static class AntigravityEndpoints
{
    private static readonly ConcurrentDictionary<string, ChatSnapshot> Read = new(StringComparer.OrdinalIgnoreCase);
    private static readonly QuotaService Quotas = new();

    public static void Register(Dispatcher calls, Func<AgyServices>? services = null)
    {
        var get = services ?? AgyServices.ForRequest;
        calls.Handle<AgyProfilesRequest, HarnessProfilesResult>(_ => Task.Run(() =>
        {
            var s = get();
            var apps = s.Profiles.Get().Select(p => Row(s, p)).ToList();
            // the tray leaves the harness out where nothing of it can be launched: the CLI runs in a terminal
            return new HarnessProfilesResult(apps, apps.Any(a => a.Can!.Launch));
        }));
        calls.Handle<AgyLaunchRequest, ProfileRunResult>(r => Task.Run(() => Launch(get(), r.ProfileId)));
        calls.Handle<AgyAddAccountRequest, ProfileRunResult>(r => Task.Run(() => AddAccount(get(), r.Name)));
        calls.Handle<AgyRenameRequest, ProfileWriteResult>(r => Task.Run(() => Rename(get(), r.ProfileId, r.Name)));
        calls.Handle<AgyRemoveRequest, ProfileWriteResult>(r => Task.Run(() => Remove(get(), r.ProfileId)));
        calls.Handle<AgyShortcutsRequest, ProfileWriteResult>(r => Task.Run(() => Shortcuts(get(), r.ProfileId)));
        calls.Handle<AgyQuotaRequest, AgyQuotaResult>(r => Task.Run(() =>
        {
            var s = get();
            var read = AgyUsage.Read(s.Usage.CacheFile(Profile(s, r.ProfileId)));
            return new AgyQuotaResult(read?.CapturedAt, read?.Groups ?? []);
        }));
        calls.Handle<AgyChatsListRequest, ChatsListResult>(r => Task.FromResult(
            Read.TryGetValue(r.ProfileId, out var snapshot) ? snapshot.Result(DateTime.Now, fromCache: true) : new ChatsListResult([], [], null, false)));
        calls.HandleJob<AgyChatsRefreshRequest, ChatsListResult>((r, _, _) => Task.FromResult(Refresh(get(), r.ProfileId)));
        calls.Handle<AgyChatsSizesRequest, ChatSizesResult>(r => Task.Run(() => ChatsEndpoints.Sizes(Read, r.ProfileId,
            chats => StorageInventory.AgySizes(Profile(get(), r.ProfileId).DataDir, chats.Select(c => c.ChatId)))));
    }

    private static AgyProfile Profile(AgyServices s, string id) =>
        s.Profiles.Get().FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new BridgeException(BridgeError.Invalid, $"no Antigravity app '{id}'");

    // the IDE has launch only, the CLI not even that; the app of the computer cannot be removed
    private static HarnessProfile Row(AgyServices s, AgyProfile p) => new(p.Id, p.Name, p.IsDefault, p.Pid is not null,
        Quotas.Read("antigravity", s.Usage.Quota(p), DateTime.UtcNow), new(p.Kind == "app", p.Kind == "app", !p.IsDefault, p.Kind != "cli"),
        AgyApp.SignedIn(p), ProfileAccounts.Antigravity(DataDir(p, s.AppData)));

    // an added account runs on its own folder; the two apps keep theirs under %APPDATA%; the CLI has none to read
    private static string? DataDir(AgyProfile p, string appData) => p.UserDataDir ?? (appData.Length == 0 || p.Kind == "cli"
        ? null : Path.Combine(appData, p.Kind == "ide" ? "Antigravity IDE" : "Antigravity"));

    private static ProfileRunResult AddAccount(AgyServices s, string name)
    {
        try { return new(s.App.AddAccount(name.Trim())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new("failed", ex.Message);
        }
    }

    // only the label changes, so a running app needs no check
    private static ProfileWriteResult Rename(AgyServices s, string id, string name)
    {
        var profile = Profile(s, id);
        try
        {
            s.Profiles.Rename(profile, name);
            return new("done");
        }
        // a name that cannot be used: nothing to retry, unlike a write that failed
        catch (AgyException ex) { return new("refused", ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new("failed", ex.Message); }
    }

    private static ProfileWriteResult Remove(AgyServices s, string id)
    {
        var profile = Profile(s, id);
        try
        {
            // guarded again inside: this only chooses the answer
            s.Profiles.Remove(profile, s.Guard);
            RemoveShortcuts(s, profile);
            return new("done");
        }
        catch (AgyException ex) when (ex.Message.StartsWith("profile-running:", StringComparison.Ordinal)) { return new("running", ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new("failed", ex.Message); }
    }

    // the profile is gone already: a link that stays only says so when it is clicked
    private static void RemoveShortcuts(AgyServices s, AgyProfile profile)
    {
        // a later account of the same name must not show these numbers
        try { s.Usage.Forget(profile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine($"agy: old quota kept: {ex.Message}"); }
        foreach (var folder in s.ShortcutFolders)
            try { AgyApp.RemoveShortcut(profile, folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                Console.WriteLine($"agy: shortcut of {profile.Name} left in {folder}: {ex.Message}");
            }
    }

    private static ProfileWriteResult Shortcuts(AgyServices s, string id)
    {
        var profile = Profile(s, id);
        try
        {
            foreach (var folder in s.ShortcutFolders) s.App.Shortcut(profile, folder, s.Launcher);
            return new("done");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return new("failed", ex.Message);
        }
    }

    private static ProfileRunResult Launch(AgyServices s, string id)
    {
        try { return new(s.App.Start(Profile(s, id))); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return new("failed", ex.Message); }
    }

    private static ChatsListResult Refresh(AgyServices s, string id) =>
        ReadProfile(Profile(s, id)).Result(DateTime.Now, fromCache: false);

    public static ChatSnapshot? Cached(string profileId) => Read.GetValueOrDefault(profileId);

    public static ChatSnapshot ReadProfile(AgyProfile profile)
    {
        var chats = AgyChats.List(profile)
            .Select(c => new ListedChat(c.ChatId, c.Title, c.Cwd, c.Activity, c.Parent, null, profile.Id)).ToList();
        var snapshot = ChatSnapshot.Of(chats, DateTime.UtcNow);
        Read[profile.Id] = snapshot;
        return snapshot;
    }
}
