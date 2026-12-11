using Switcher.Core;

namespace Switcher;

[Bridge("quota.all")] public sealed record QuotaAllRequest : IRequest<QuotaAllResult>;
public sealed record QuotaAllResult(IReadOnlyList<ProfileQuota> Quotas);

// read only, so not a write: the old switcher running does not refuse it
[Bridge("quota.refresh")] public sealed record QuotaRefreshRequest(string ProfileKey) : IRequest<QuotaRefreshResult>;
/// <summary><paramref name="TrayHint"/>: Claude's reading is old. It records a new one only while the profile is
/// <paramref name="Running"/>, when its tray icon is used.</summary>
public sealed record QuotaRefreshResult(ProfileQuota Quota, bool TrayHint, bool Running);
[BridgeEvent("quota.changed")] public sealed record QuotaChangedEvent(string ProfileKey, ProfileQuota Quota);

public static class QuotaEndpoints
{
    // one instance, so a usage file is parsed again only when it changes
    private static readonly QuotaService Quotas = new();

    /// <summary><paramref name="find"/> answers a harness and profile id: the profile and whether it runs. Tests give temp folders.</summary>
    public static void Register(Dispatcher calls, Func<string, string, (QuotaProfile Profile, bool Running)?>? find = null, QuotaWatch? watch = null,
        Func<AgyServices>? antigravity = null)
    {
        var agy = antigravity ?? AgyServices.Windows;
        var profiles = find ?? Find;
        var watches = watch ?? new QuotaWatch();
        calls.Handle<QuotaAllRequest, QuotaAllResult>(_ => Task.Run(ReadAll));
        calls.Handle<QuotaRefreshRequest, QuotaRefreshResult>(r => Task.Run(() => r.ProfileKey.StartsWith("agy|", StringComparison.Ordinal)
            ? Ask(agy(), r.ProfileKey)
            : Refresh(calls, profiles, watches, r.ProfileKey)));
    }

    private static QuotaAllResult ReadAll()
    {
        var all = ProfilesList.Local();
        return new(all.Get(skipStatus: true)
            .Select(p => Quotas.Read("claude", new QuotaProfile(p.Id, p.Name, all.UsageDirs(p)), DateTime.UtcNow)).ToList());
    }

    private static (QuotaProfile, bool)? Find(string harness, string id)
    {
        if (harness == "codex")
        {
            // a rollout is read the same whether Codex runs or not
            var codex = CodexServices.Windows().Profiles.Known().FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            return codex is null ? null : (new QuotaProfile(codex.Id, codex.Name, CodexHome: codex.CodexHome), true);
        }
        var all = ProfilesList.Local();
        var claude = all.Get().FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        return claude is null ? null : (new QuotaProfile(claude.Id, claude.Name, all.UsageDirs(claude)), claude.Pid is not null);
    }

    // the one place agy is run: the user asked. Why it gave no new numbers is the note over the kept ones
    private static QuotaRefreshResult Ask(AgyServices s, string key)
    {
        var profile = s.Profiles.Get().FirstOrDefault(p => p.Id.Equals(key["agy|".Length..], StringComparison.OrdinalIgnoreCase))
            ?? throw new BridgeException(BridgeError.Invalid, $"no profile '{key}'");
        var failure = s.Usage.Refresh(profile, DateTime.UtcNow);
        var quota = Quotas.Read("antigravity", s.Usage.Quota(profile), DateTime.UtcNow);
        return new(failure is null ? quota : quota with { Note = failure }, false, profile.Pid is not null);
    }

    private static QuotaRefreshResult Refresh(Dispatcher calls, Func<string, string, (QuotaProfile Profile, bool Running)?> find, QuotaWatch watches, string key)
    {
        var (harness, id) = key.Split('|', 2) is [var h, var i] ? (h, i) : ("", "");
        var (profile, running) = (harness is "claude" or "codex" ? find(harness, id) : null)
            ?? throw new BridgeException(BridgeError.Invalid, $"no profile '{key}'");
        var quota = Quotas.Read(harness, profile, DateTime.UtcNow);
        if (harness != "claude") return new(quota, false, running);

        if (running && QuotaService.ClaudeHistoryFile(profile) is { } file)
        {
            watches.Arm(key, file, () => Push(calls, key, profile, quota.CapturedAt));
            // a sample written between the read and the watch would raise nothing
            quota = Quotas.Read(harness, profile, DateTime.UtcNow);
        }
        return new(quota, quota.Stale || quota.CapturedAt is null, running);
    }

    // runs on the watcher's thread; true ends the watch
    private static bool Push(Dispatcher calls, string key, QuotaProfile profile, string? before)
    {
        var next = Quotas.Read("claude", profile, DateTime.UtcNow);
        if (next.CapturedAt is null || next.CapturedAt == before) return false;
        // the window can close while the sample arrives
        try { calls.Emit(new QuotaChangedEvent(key, next)); }
        catch (InvalidOperationException) { }
        return true;
    }
}
