using System.Diagnostics;
using Switcher.Core;

namespace Switcher;

[Bridge("ping")] public sealed record PingRequest : IRequest<PingResult>;
public sealed record PingResult(string Reply);

[Bridge("app.info")] public sealed record AppInfoRequest : IRequest<AppInfo>;
public sealed record AppInfo(string? AppUserModelId, int Pid, bool WritesBlocked);

[Bridge("profiles.list")] public sealed record ProfilesListRequest : IRequest<IReadOnlyList<ProfileSummary>>;
public sealed record ProfileSummary(string Id, string Name, bool IsDefault, Quota Quota);

[Bridge("chats.list")] public sealed record ChatsListRequest(string ProfileId) : IRequest<ChatList>;
public sealed record ChatList(IReadOnlyList<ChatInfo> Chats, long ReadMs, long UiThreadLongestGapMs);
[BridgeEvent("chats.progress")] public sealed record ChatsProgress(int Done, int Total);

[Bridge("locks.who")] public sealed record LocksWhoRequest(string ProfileId) : IRequest<LockHolders>;
public sealed record LockHolders(string File, IReadOnlyList<FileHolder> Holders);

[Bridge("ui.rendered")] public sealed record UiRenderedRequest(int Rows, double RenderMs) : IRequest<UiRendered>;
public sealed record UiRendered(long SinceStartMs);

/// <summary>The methods of the spike's page. Everything here only reads.</summary>
public static class AppEndpoints
{
    public static void Register(Dispatcher calls, HostContext host)
    {
        calls.Handle<PingRequest, PingResult>(_ => Task.FromResult(new PingResult(Pong())));
        calls.Handle<AppInfoRequest, AppInfo>(_ => Task.FromResult(new AppInfo(Win32.GetWindowAppId(host.WindowHandle()), Environment.ProcessId, calls.WritesBlocked)));
        calls.Handle<ProfilesListRequest, IReadOnlyList<ProfileSummary>>(_ => Task.Run(ListProfiles));
        calls.Handle<ChatsListRequest, ChatList>(r => ListChatsAsync(calls, r.ProfileId));
        calls.Handle<LocksWhoRequest, LockHolders>(r => Task.Run(() => WhoLocks(r.ProfileId)));
        calls.Handle<UiRenderedRequest, UiRendered>(r =>
        {
            Console.WriteLine($"host: UI rendered {r.Rows} rows, {host.Started.ElapsedMilliseconds} ms after process start; render {r.RenderMs:0} ms");
            return Task.FromResult(new UiRendered(host.Started.ElapsedMilliseconds));
        });
    }

    // edited by the hot reload measurement
    private static string Pong() => "pong";

    private static (ProfilesList All, ProfileListItem Profile) Find(string id) => ProfilesList.Local() is var all
        && all.Get(skipStatus: true).FirstOrDefault(p => p.Id == id) is { } found ? (all, found) : throw new BridgeException(BridgeError.Invalid, $"no profile '{id}'");

    private static IReadOnlyList<ProfileSummary> ListProfiles() => ProfilesList.Local() is var all
        ? all.Get(skipStatus: true).Select(p => new ProfileSummary(p.Id, p.Name, p.IsDefault, QuotaReader.Read(p, all.UsageDirs(p), DateTime.UtcNow))).ToList() : [];

    private static LockHolders WhoLocks(string profileId)
    {
        var (all, profile) = Find(profileId);
        // newer Store builds keep Default's data (and its lockfile) beside the session root, not in the profile path
        var file = all.UsageDirs(profile).Select(d => Path.Combine(d, "lockfile")).FirstOrDefault(File.Exists) ?? Path.Combine(profile.Path, "lockfile");
        return new LockHolders(file, File.Exists(file) ? RestartManager.WhoHolds(file) : []);
    }

    private static async Task<ChatList> ListChatsAsync(Dispatcher calls, string profileId)
    {
        var (all, profile) = Find(profileId);
        // the longest pause of the UI thread while the records are read: a timer on that thread notices when it is blocked
        var clock = Stopwatch.StartNew();
        long last = 0, longestGap = 0;
        using var beat = new System.Windows.Forms.Timer { Interval = 15 };
        beat.Tick += (_, _) => { var now = clock.ElapsedMilliseconds; longestGap = Math.Max(longestGap, now - last); last = now; };
        beat.Start();
        var chats = await Task.Run(() => ChatReader.Read(all.SessionRoot(profile), (done, total) => calls.Emit(new ChatsProgress(done, total))));
        longestGap = Math.Max(longestGap, clock.ElapsedMilliseconds - last);
        return new ChatList(chats, clock.ElapsedMilliseconds, longestGap);
    }
}
