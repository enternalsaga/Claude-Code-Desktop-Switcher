using System.Text.Json;

namespace Switcher.Core;

/// <summary>What Orca's cleanup says of one folder: "would remove", or why it keeps it. A value of a newer Orca is passed on as it is.</summary>
public sealed record OrcaVerdict(string Path, string Verdict);

/// <summary><paramref name="Reason"/>: why there is nothing to show, "" when there is. Times are Orca's, in milliseconds since 1970;
/// no <paramref name="NextRunAt"/>: no cleanup rule is on. The chats are those of every run in the report.</summary>
public sealed record OrcaCleanupReport(string Reason, long? LastRunAt, string Trigger, int Removed, long FreedBytes, long? NextRunAt,
    int ChatsDeleted, long ChatsFreedBytes, IReadOnlyList<OrcaVerdict> Rows);

/// <summary><paramref name="Bytes"/>: our own walk of the folders Orca would remove, as its preview carries no sizes.</summary>
public sealed record OrcaCleanupPreview(string Reason, int Count, long Bytes, IReadOnlyList<OrcaVerdict> Rows);

/// <summary>UI-51C: Orca's Workspace Cleanup, through its two read-only verbs. Its run verb is never used.</summary>
public sealed partial class OrcaClean
{
    private const string NotRunning = "Orca not running";

    private static OrcaCleanupReport NoReport(string reason) => new(reason, null, "", 0, 0, null, 0, 0, []);

    private OrcaCleanupReport Report()
    {
        if (Call("workspace", "cleanup", "report") is not { } result || !IsList(result, "runs"))
            return NoReport("Orca's cleanup report could not be read.");
        // newest first
        var runs = Items(result, "runs").ToList();
        var last = runs.FirstOrDefault();
        var rows = Items(last, "rows").Select(row => new OrcaVerdict(Folder(Text(row, "path")),
            Text(row, "keepCause") is { Length: > 0 } cause ? cause : Text(row, "outcome"))).ToList();
        return new("", Number(last, "finishedAt"), Text(last, "trigger"), (int)(Number(last, "counts", "removed") ?? 0),
            Number(last, "freedBytes") ?? 0, Number(result, "nextRunAt"), (int)runs.Sum(r => Number(r, "chatHistory", "deleted") ?? 0),
            runs.Sum(r => Number(r, "chatHistory", "freedBytes") ?? 0), rows);
    }

    /// <summary>Asked now: what Orca's rules would remove, and how much that is on disk.</summary>
    public OrcaCleanupPreview Preview(CancellationToken cancel = default)
    {
        static OrcaCleanupPreview No(string reason) => new(reason, 0, 0, []);
        if (Unreachable().Length > 0) return No(NotRunning);
        if (Call("workspace", "cleanup", "preview") is not { } result || !IsList(result, "rows"))
            return No("Orca's cleanup preview could not be read.");
        var rows = new List<OrcaVerdict>();
        var count = 0;
        var bytes = 0L;
        foreach (var row in Items(result, "rows"))
        {
            var (path, action) = (Folder(Text(row, "path")), Text(row, "evaluation", "action"));
            var would = action is "delete" or "archive";
            rows.Add(new(path, would ? "would remove" : action == "keep" && Text(row, "evaluation", "cause") is { Length: > 0 } cause ? cause : action));
            if (!would) continue;
            count++;
            // names and sizes only; a folder that is gone takes nothing
            foreach (var file in StorageGuard.Files(path))
            {
                cancel.ThrowIfCancellationRequested();
                bytes += OrcaWorkers.Length(file);
            }
        }
        return new("", count, bytes, rows);
    }

    private static string Folder(string path) => path.Replace('/', '\\').TrimEnd('\\');

    private static bool IsList(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array;

    private static long? Number(JsonElement e, params string[] path)
    {
        foreach (var name in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out e)) return null;
        return e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var value) ? value : null;
    }
}
