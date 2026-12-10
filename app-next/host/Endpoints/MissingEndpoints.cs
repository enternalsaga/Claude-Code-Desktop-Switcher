using Switcher.Core;

namespace Switcher;

[Bridge("missing.find")] public sealed record MissingFindRequest(string ProfileId) : IJobRequest<MissingList>;
public sealed record MissingList(IReadOnlyList<MissingChat> Chats);

[Bridge("missing.repair", Write = true)]
public sealed record MissingRepairRequest(string ProfileId, IReadOnlyList<string> Paths) : IJobRequest<RepairResult>;

/// <summary>
/// "Why is a chat missing?": the transcripts a profile does not list, and the repair that gives them a chat record. The
/// repair takes only paths from the page: it reads and plans again before it writes.
/// </summary>
public static class MissingEndpoints
{
    public static void Register(Dispatcher calls) => Register(calls, Find, ChatOpsEndpoints.Repair);

    public static void Register(Dispatcher calls, Func<string, IProgress<CoreProgress>, CancellationToken, IReadOnlyList<MissingChat>> find,
        Func<ChatRepair> repair)
    {
        calls.HandleJob<MissingFindRequest, MissingList>((r, progress, cancel) =>
            Task.FromResult(new MissingList(find(r.ProfileId, progress, cancel))));
        calls.HandleJob<MissingRepairRequest, RepairResult>((r, progress, cancel) =>
        {
            var wanted = new HashSet<string>(r.Paths, StringComparer.OrdinalIgnoreCase);
            var items = find(r.ProfileId, progress, cancel).Where(c => wanted.Contains(c.Path)).ToList();
            var fix = repair();
            return Task.FromResult(fix.Apply(fix.Plan(r.ProfileId, items, cancel), cancel));
        });
    }

    private static IReadOnlyList<MissingChat> Find(string profileId, IProgress<CoreProgress> progress, CancellationToken cancel)
    {
        progress.Report(new CoreProgress(0, 0, "Reading chat records…"));
        var all = ProfilesList.Local();
        var profiles = all.Get(skipStatus: true);
        var profile = profiles.FirstOrDefault(p => p.Id == profileId) ?? throw new BridgeException(BridgeError.Invalid, $"no profile '{profileId}'");
        string? failure = null;
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        var chats = MissingChats.FindClaude(profile.Id, all.SessionRoot(profile), profiles.Select(all.SessionRoot), home,
            log: m => failure = m, progress: progress, ct: cancel);
        // the service answers an error with an empty list, which must not read as "nothing is missing"
        return failure is null ? chats : throw new BridgeException(BridgeError.Internal, failure);
    }
}
