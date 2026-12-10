namespace Switcher.Core;

/// <summary>What Clear would do to one chat: why it is refused ("" when it is not), and the bytes its history files hold.</summary>
public sealed record ClearPreview(string Refusal, long Bytes = 0, bool FreesNoSpace = false);

public sealed partial class StorageClearer
{
    private const string CloudOnly = "cloud-placeholder: the transcript is only on OneDrive; open it once so it downloads, then clear it.";
    private const string AgyOpen = "The conversation is open in another program.";

    /// <summary>Reads only. Clear asks everything again; what it can learn only by changing a copy is not known here.</summary>
    public ClearPreview Preview(StorageSession session, StorageGuardOptions options)
    {
        if (session.Harness is not ("claude" or "codex" or "antigravity")) return new(Unclearable(session));
        if (Refusal(session, options) is { Length: > 0 } why) return new(why);
        try
        {
            return session.Harness switch
            {
                "codex" => PreviewCodex(session),
                "antigravity" => PreviewAntigravity(session),
                _ => PreviewClaude(session),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StorageException) { return new(ex.Message); }
    }

    private static string Unclearable(StorageSession session) => $"{session.Harness} sessions cannot be cleared.";

    private string Refusal(StorageSession session, StorageGuardOptions options)
    {
        var safe = StorageGuard.Check(session, options, machine);
        if (!safe.Safe) return safe.Reason;
        // the guard leaves a running Codex alone: its app shares one home for every chat
        var open = (options.Running ?? new StorageRunning()).Of("codex");
        return session.Harness == "codex" && session.Profiles.Where(p => open.Contains(p.Id, StringComparer.OrdinalIgnoreCase)).ToList() is { Count: > 0 } busy
            ? $"Close {string.Join(", ", busy.Select(p => p.Name))} first: its app is running."
            : "";
    }

    // folders first: if one cannot go, the transcript is still whole
    private static List<StoragePart> ClaudeHistory(StorageSession session) =>
        session.Parts.Where(p => p.Role == "cli-dir").Concat(session.Parts.Where(p => p.Role == "transcript")).ToList();

    // reading one would make OneDrive download all of it, for one line
    private static bool OnlyInCloud(IEnumerable<StoragePart> history) =>
        history.Any(p => p.Role == "transcript" && File.Exists(p.Path) && DirMeasure.IsCloudPlaceholder(File.GetAttributes(p.Path)));

    private static ClearPreview PreviewClaude(StorageSession session)
    {
        var history = ClaudeHistory(session);
        return OnlyInCloud(history) ? new(CloudOnly) : new("", history.Sum(p => p.Bytes));
    }

    private string CodexHome(StorageSession session)
    {
        var profile = session.Profiles.Count > 0 ? session.Profiles[0].Id : "";
        return roots.CodexHomes.FirstOrDefault(h => h.Id.Equals(profile, StringComparison.OrdinalIgnoreCase))?.Home
            ?? throw new StorageException($"codex-home-unknown: no CODEX_HOME is known for profile '{profile}'.");
    }

    private ClearPreview PreviewCodex(StorageSession session)
    {
        if (DirectFiles(session, CodexHome(session), out var rollout, out _, out var busy)) return new("", new FileInfo(rollout).Length);
        // Codex reverts it, and keeps the old files
        return busy.Length > 0 ? new(busy) : new("", FreesNoSpace: true);
    }

    private ClearPreview PreviewAntigravity(StorageSession session)
    {
        if (Database(session) is not { } database) return new(UnknownAgy);
        var home = AgyHome(session);
        if (Running(session, home, database)) return new(AgyOpen);
        var originals = Originals(Path.Combine(home, "brain", session.Id, ".system_generated"), database);
        return new("", originals.Sum(path => Directory.Exists(path) ? StorageGuard.Files(path).Sum(f => f.Length) : new FileInfo(path).Length));
    }
}
