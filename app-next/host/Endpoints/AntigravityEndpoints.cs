using System.Collections.Concurrent;
using System.Diagnostics;
using Switcher.Core;

namespace Switcher;

[Bridge("agy.profiles")] public sealed record AgyProfilesRequest : IRequest<HarnessProfilesResult>;
[Bridge("agy.launch", Write = true)] public sealed record AgyLaunchRequest(string ProfileId) : IRequest<ProfileRunResult>;
[Bridge("agyChats.list")] public sealed record AgyChatsListRequest(string ProfileId) : IRequest<ChatsListResult>;
[Bridge("agyChats.refresh")] public sealed record AgyChatsRefreshRequest(string ProfileId) : IJobRequest<ChatsListResult>;
[Bridge("agyChats.sizes")] public sealed record AgyChatsSizesRequest(string ProfileId) : IRequest<ChatSizesResult>;

/// <summary>What the Antigravity methods work with. Tests give temp folders and doubles, so no test starts Antigravity.</summary>
public sealed record AgyServices(AgyProfiles Profiles, Func<int, bool> ShowWindow, Action<string> Start)
{
    /// <summary>Made anew for each call: the process map is a cache and not shared between threads.</summary>
    public static AgyServices Windows()
    {
        var map = new RunningMap(new WmiProcessSource());
        var profiles = new AgyProfiles(
            Path.Combine(InstallFolders.Current().LocalAppData, "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), exe => map.Antigravity(exe));
        // through the shell, as the user would start it: no arguments and no environment of ours
        return new AgyServices(profiles, new WindowsClaudeShell().ShowWindow,
            exe => Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose());
    }
}

/// <summary>The Antigravity page: the installed apps with their run state, their chats and launch. No quota, no account switch.</summary>
public static class AntigravityEndpoints
{
    private static readonly ConcurrentDictionary<string, ChatSnapshot> Read = new(StringComparer.OrdinalIgnoreCase);

    public static void Register(Dispatcher calls, Func<AgyServices>? services = null)
    {
        var get = services ?? AgyServices.Windows;
        calls.Handle<AgyProfilesRequest, HarnessProfilesResult>(_ => Task.Run(() =>
        {
            var apps = get().Profiles.Get().Select(p => new HarnessProfile(p.Id, p.Name, false, p.Pid is not null, null)).ToList();
            return new HarnessProfilesResult(apps, apps.Count > 0);
        }));
        calls.Handle<AgyLaunchRequest, ProfileRunResult>(r => Task.Run(() => Launch(get(), r.ProfileId)));
        calls.Handle<AgyChatsListRequest, ChatsListResult>(r => Task.FromResult(
            Read.TryGetValue(r.ProfileId, out var snapshot) ? snapshot.Result(DateTime.Now, fromCache: true) : new ChatsListResult([], [], null, false)));
        calls.HandleJob<AgyChatsRefreshRequest, ChatsListResult>((r, _, _) => Task.FromResult(Refresh(get(), r.ProfileId)));
        calls.Handle<AgyChatsSizesRequest, ChatSizesResult>(r => Task.Run(() => ChatsEndpoints.Sizes(Read, r.ProfileId,
            chats => StorageInventory.AgySizes(Profile(get(), r.ProfileId).DataDir, chats.Select(c => c.ChatId)))));
    }

    private static AgyProfile Profile(AgyServices s, string id) =>
        s.Profiles.Get().FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new BridgeException(BridgeError.Invalid, $"no Antigravity app '{id}'");

    private static ProfileRunResult Launch(AgyServices s, string id)
    {
        try { return new(s.Profiles.Launch(Profile(s, id), s.ShowWindow, s.Start)); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return new("failed", ex.Message); }
    }

    private static ChatsListResult Refresh(AgyServices s, string id)
    {
        var profile = Profile(s, id);
        var chats = AgyChats.List(profile)
            .Select(c => new ListedChat(c.ChatId, c.Title, c.Cwd, c.Activity, c.Parent, null, profile.Id)).ToList();
        var snapshot = ChatSnapshot.Of(chats, DateTime.UtcNow);
        Read[profile.Id] = snapshot;
        return snapshot.Result(DateTime.Now, fromCache: false);
    }
}
