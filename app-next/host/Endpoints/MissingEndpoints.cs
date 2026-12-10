using Switcher.Core;

namespace Switcher;

[Bridge("missing.find")] public sealed record MissingFindRequest(string ProfileId) : IJobRequest<MissingList>;
public sealed record MissingList(IReadOnlyList<MissingChat> Chats);

/// <summary>"Why is a chat missing?": the transcripts a profile does not list. Reads only; repair is not here yet.</summary>
public static class MissingEndpoints
{
    public static void Register(Dispatcher calls) =>
        calls.HandleJob<MissingFindRequest, MissingList>((r, progress, cancel) => Task.FromResult(Find(r.ProfileId, progress, cancel)));

    private static MissingList Find(string profileId, IProgress<CoreProgress> progress, CancellationToken cancel)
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
        return failure is null ? new MissingList(chats) : throw new BridgeException(BridgeError.Internal, failure);
    }
}
