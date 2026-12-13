using System.Collections.Concurrent;
using Switcher.Core;

namespace Switcher;

[Bridge("codex.profiles")] public sealed record CodexProfilesRequest : IRequest<HarnessProfilesResult>;
[Bridge("codex.launch", Write = true)] public sealed record CodexLaunchRequest(string ProfileId) : IRequest<ProfileRunResult>;
// not a job: the tray calls it too, and only an answered call reaches there
[Bridge("codex.addAccount", Write = true)] public sealed record CodexAddAccountRequest(string Name) : IRequest<ProfileRunResult>;
[Bridge("codex.shortcuts", Write = true)] public sealed record CodexShortcutsRequest(string ProfileId) : IRequest<ProfileRunResult>;
[Bridge("codex.rename", Write = true)] public sealed record CodexRenameRequest(string ProfileId, string Name) : IRequest<ProfileRunResult>;
[Bridge("codexChats.list")] public sealed record CodexChatsListRequest(string ProfileId) : IRequest<ChatsListResult>;
[Bridge("codexChats.refresh")] public sealed record CodexChatsRefreshRequest(string ProfileId) : IJobRequest<ChatsListResult>;
[Bridge("codexChats.rename", Write = true)] public sealed record CodexChatsRenameRequest(IReadOnlyList<RenameItem> Items) : IRequest<ChatsRenameResult>;
[Bridge("codexChats.sizes")] public sealed record CodexChatsSizesRequest(string ProfileId) : IRequest<ChatSizesResult>;
[Bridge("codexMissing.find")] public sealed record CodexMissingFindRequest(string ProfileId) : IJobRequest<MissingList>;
[Bridge("codexMissing.repair", Write = true)]
public sealed record CodexMissingRepairRequest(string ProfileId, IReadOnlyList<string> Paths) : IJobRequest<RepairResult>;

/// <summary>What may be done with an Antigravity row besides launching it.</summary>
public sealed record HarnessActions(bool Rename, bool Shortcuts, bool Remove, bool Launch = true);

/// <summary>
/// A profile of another harness than Claude. <paramref name="Quota"/> is null where there is none.
/// <paramref name="Can"/> and <paramref name="SignedIn"/> are said for Antigravity only; SignedIn only for an added account.
/// </summary>
public sealed record HarnessProfile(string Id, string Name, bool IsOriginal, bool Running, ProfileQuota? Quota,
    HarnessActions? Can = null, bool? SignedIn = null, string? Account = null);
/// <summary><paramref name="Installed"/> is false where the app itself is not on this computer: the tray then leaves it out.</summary>
public sealed record HarnessProfilesResult(IReadOnlyList<HarnessProfile> Profiles, bool Installed = true);

/// <summary>What the Codex methods work with. Tests give a temp home and doubles, so no test starts Codex.</summary>
public sealed record CodexServices(
    CodexProfiles Profiles, CodexApp App, ProfileGuard Guard, Func<SafeWriter> Writer, Func<CodexProfile, string, bool> Register,
    LauncherCommand Launcher, IReadOnlyList<string> ShortcutFolders)
{
    /// <summary>An app-server on a CODEX_HOME; null where Codex cannot be run (a test that renames nothing).</summary>
    public Func<string, CodexAppServer>? Server { get; init; }

    /// <summary>Made anew for each call: the process map is a cache and not shared between threads.</summary>
    public static CodexServices Windows()
    {
        var root = Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles");
        var map = new RunningMap(new WmiProcessSource());
        var guard = new ProfileGuard(map);
        var profiles = new CodexProfiles(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            new SettingsStore(Path.Combine(root, "settings.json")), () => map.Codex(), guard);
        var app = new CodexApp(profiles, new WindowsCodexSystem(), new WindowsClaudeShell().ShowWindow);
        CodexAppServer Start(string home) => CodexAppServer.Start(app.Find().CodexExe ?? throw new IOException("codex.exe was not found."), home);
        return new CodexServices(profiles, app, guard, () => new SafeWriter(Path.Combine(root, ".switcher")),
        (profile, thread) => CodexThreads.Register(profile, thread, Start),
        ProfileMachine.HostCommand(Path.Combine(root, ".switcher")),
        ProfileShortcuts.UserDirectories()) { Server = Start };
    }
}

/// <summary>
/// The Codex page: its profiles with run state and quota, their chats, launch, add account, shortcuts and "Why is a chat missing?".
/// Whatever writes or launches is refused while the old switcher runs.
/// </summary>
public static class CodexEndpoints
{
    // one instance, so a rollout is parsed again only when it changes
    private static readonly QuotaService Quotas = new();
    private static readonly ConcurrentDictionary<string, ChatSnapshot> Read = new(StringComparer.OrdinalIgnoreCase);

    public static void Register(Dispatcher calls, Func<CodexServices>? services = null)
    {
        var get = services ?? CodexServices.Windows;
        calls.Handle<CodexProfilesRequest, HarnessProfilesResult>(_ => Task.Run(() => List(get())));
        calls.Handle<CodexLaunchRequest, ProfileRunResult>(r => Task.Run(() => Launch(get(), r.ProfileId)));
        calls.Handle<CodexAddAccountRequest, ProfileRunResult>(r => Task.Run(() => AddAccount(get(), r.Name)));
        calls.Handle<CodexShortcutsRequest, ProfileRunResult>(r => Task.Run(() => Shortcuts(get(), r.ProfileId)));
        calls.Handle<CodexRenameRequest, ProfileRunResult>(r => Task.Run(() => Rename(get(), r.ProfileId, r.Name)));
        calls.Handle<CodexChatsListRequest, ChatsListResult>(r => Task.FromResult(
            Read.TryGetValue(r.ProfileId, out var snapshot) ? snapshot.Result(DateTime.Now, fromCache: true) : new ChatsListResult([], [], null, false)));
        calls.HandleJob<CodexChatsRefreshRequest, ChatsListResult>((r, _, _) => Task.FromResult(Refresh(get(), r.ProfileId)));
        calls.Handle<CodexChatsRenameRequest, ChatsRenameResult>(r => Task.Run(() => RenameChats(get(), r.Items)));
        calls.Handle<CodexChatsSizesRequest, ChatSizesResult>(r => Task.Run(() => ChatsEndpoints.Sizes(Read, r.ProfileId,
            chats => StorageInventory.CodexSizes(Profile(get(), r.ProfileId).CodexHome, chats.Select(c => c.ChatId)))));
        calls.HandleJob<CodexMissingFindRequest, MissingList>((r, progress, cancel) =>
        {
            progress.Report(new CoreProgress(0, 0, "Reading rollouts…"));
            var s = get();
            return Task.FromResult(new MissingList(Find(s, Profile(s, r.ProfileId), cancel)));
        });
        calls.HandleJob<CodexMissingRepairRequest, RepairResult>((r, _, cancel) =>
        {
            var s = get();
            var profile = Profile(s, r.ProfileId);
            // the page only names rollouts: they are found and planned again before anything is written
            var wanted = new HashSet<string>(r.Paths, StringComparer.OrdinalIgnoreCase);
            var items = Find(s, profile, cancel).Where(c => wanted.Contains(c.Path)).ToList();
            var repair = Repair(s);
            return Task.FromResult(repair.Apply(repair.Plan(profile.Id, items)));
        });
    }

    private static CodexProfile Profile(CodexServices s, string id) =>
        s.Profiles.Known().FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new BridgeException(BridgeError.Invalid, $"no Codex profile '{id}'");

    private static HarnessProfilesResult List(CodexServices s) => new(s.Profiles.Get().Select(p => new HarnessProfile(
        p.Id, p.Name, p.IsDefault, p.Pid is not null,
        Quotas.Read("codex", new QuotaProfile(p.Id, p.Name, CodexHome: p.CodexHome), DateTime.UtcNow),
        Account: ProfileAccounts.Codex(p.CodexHome))).ToList(), s.App.Find().Installed);

    // "codex login" is waited for, so this answers only when the sign-in ended
    private static ProfileRunResult AddAccount(CodexServices s, string name)
    {
        try { return new(s.App.AddAccount(name.Trim())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new("failed", ex.Message);
        }
    }

    private static ProfileRunResult Shortcuts(CodexServices s, string id)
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

    // only the label changes: the folder and CODEX_HOME stay, so a running Codex needs no check
    private static ProfileRunResult Rename(CodexServices s, string id, string name)
    {
        var profile = Profile(s, id);
        try
        {
            s.Profiles.Rename(profile, name);
            return new("done");
        }
        // a name that cannot be used: nothing to retry, unlike a write that failed
        catch (CodexException ex) { return new("refused", ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new("failed", ex.Message); }
    }

    private static ChatsRenameResult RenameChats(CodexServices s, IReadOnlyList<RenameItem> items) =>
        new(new CodexRename(() => s.Profiles.Known(), s.Guard,
            s.Server ?? throw new BridgeException(BridgeError.Internal, "codex app-server cannot be started."),
            m => Console.WriteLine($"codex: {m}")).Apply(items));

    private static ProfileRunResult Launch(CodexServices s, string id)
    {
        try { return new(s.App.Start(Profile(s, id))); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return new("failed", ex.Message); }
    }

    private static ChatsListResult Refresh(CodexServices s, string id) =>
        ReadProfile(Profile(s, id)).Result(DateTime.Now, fromCache: false);

    public static ChatSnapshot? Cached(string profileId) => Read.GetValueOrDefault(profileId);

    public static ChatSnapshot ReadProfile(CodexProfile profile)
    {
        string? failure = null;
        var chats = CodexChats.List(profile, m => failure = m)
            .Select(c => new ListedChat(c.ChatId, c.Title, c.Cwd, c.Activity, c.Parent, null, profile.Id, Source: c.Source)).ToList();
        // the service answers an error with an empty list, which must not read as "no chats"
        if (chats.Count == 0 && failure is not null) throw new BridgeException(BridgeError.Internal, failure);
        var snapshot = ChatSnapshot.Of(chats, DateTime.UtcNow);
        Read[profile.Id] = snapshot;
        return snapshot;
    }

    private static CodexRepair Repair(CodexServices s, Action<string>? log = null) =>
        new(() => s.Profiles.Known(), s.Writer(), s.Guard, s.Register, log ?? (m => Console.WriteLine($"codex: {m}")));

    private static List<MissingChat> Find(CodexServices s, CodexProfile profile, CancellationToken cancel)
    {
        string? failure = null;
        var found = Repair(s, m => failure = m).Find(profile, ct: cancel);
        return failure is null ? found : throw new BridgeException(BridgeError.Internal, failure);
    }
}
