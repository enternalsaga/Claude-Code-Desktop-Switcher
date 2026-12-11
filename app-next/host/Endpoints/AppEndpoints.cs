using Switcher.Core;

namespace Switcher;

[Bridge("ping")] public sealed record PingRequest : IRequest<PingResult>;
public sealed record PingResult(string Reply);

[Bridge("app.info")] public sealed record AppInfoRequest : IRequest<AppInfo>;
public sealed record AppInfo(string? AppUserModelId, int Pid, bool WritesBlocked);

[Bridge("profiles.list")] public sealed record ProfilesListRequest : IRequest<IReadOnlyList<ProfileSummary>>;
public sealed record ProfileSummary(string Id, string Name, bool IsDefault, string? Account);

[Bridge("locks.who")] public sealed record LocksWhoRequest(string ProfileId) : IRequest<LockHolders>;
public sealed record LockHolders(string File, IReadOnlyList<FileHolder> Holders);

[Bridge("ui.rendered")] public sealed record UiRenderedRequest(int Rows, double RenderMs) : IRequest<UiRendered>;
public sealed record UiRendered(long SinceStartMs);

/// <summary>The app's own methods and the profile list. Only the list writes: it remembers Claude Code's account (UI-31).</summary>
public static class AppEndpoints
{
    public static void Register(Dispatcher calls, HostContext host)
    {
        calls.Handle<PingRequest, PingResult>(_ => Task.FromResult(new PingResult(Pong())));
        calls.Handle<AppInfoRequest, AppInfo>(_ => Task.FromResult(new AppInfo(Win32.GetWindowAppId(host.WindowHandle()), Environment.ProcessId, calls.WritesBlocked)));
        calls.Handle<ProfilesListRequest, IReadOnlyList<ProfileSummary>>(_ => Task.Run(() => ListProfiles(!calls.WritesBlocked)));
        calls.Handle<LocksWhoRequest, LockHolders>(r => Task.Run(() => WhoLocks(r.ProfileId)));
        calls.Handle<UiRenderedRequest, UiRendered>(r =>
        {
            Console.WriteLine($"host: UI rendered {r.Rows} rows, {host.Started.ElapsedMilliseconds} ms after process start; render {r.RenderMs:0} ms");
            return Task.FromResult(new UiRendered(host.Started.ElapsedMilliseconds));
        });
    }

    // edited by the hot reload measurement
    private static string Pong() => "pong";

    /// <summary>One profile and the list that knows where its data is. Slow enough to stay off the UI thread.</summary>
    internal static (ProfilesList All, ProfileListItem Profile) Find(string id)
    {
        var all = ProfilesList.Local();
        var profile = all.Get(skipStatus: true).FirstOrDefault(p => p.Id == id) ?? throw new BridgeException(BridgeError.Invalid, $"no profile '{id}'");
        return (all, profile);
    }

    // without status, so Windows is not asked for processes
    private static IReadOnlyList<ProfileSummary> ListProfiles(bool mayWrite)
    {
        var all = ProfilesList.Local();
        var cli = ProfileAccounts.ClaudeCode(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json"));
        var settings = new SettingsStore(Path.Combine(InstallFolders.Current().LocalAppData, "ClaudeProfiles", "settings.json"));
        var known = ProfileAccounts.Remember(settings, cli, mayWrite);
        return all.Get(skipStatus: true)
            .Select(p => new ProfileSummary(p.Id, p.Name, p.IsDefault, ProfileAccounts.ClaudeProfile(all.SessionRoot(p), known))).ToList();
    }

    private static LockHolders WhoLocks(string profileId)
    {
        var (all, profile) = Find(profileId);
        // newer Store builds keep Default's data (and its lockfile) beside the session root, not in the profile path
        var file = all.UsageDirs(profile).Select(d => Path.Combine(d, "lockfile")).FirstOrDefault(File.Exists) ?? Path.Combine(profile.Path, "lockfile");
        return new LockHolders(file, File.Exists(file) ? RestartManager.WhoHolds(file) : []);
    }
}
