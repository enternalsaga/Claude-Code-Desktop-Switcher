using Switcher.Core;

namespace Switcher;

/// <summary>UI-48: what this app holds in the quarantine. Reads only.</summary>
[Bridge("storage.quarantine.list")] public sealed record QuarantineListRequest : IRequest<QuarantineView>;
[Bridge("storage.quarantine.restore", Write = true)] public sealed record QuarantineRestoreRequest(string Id) : IRequest<QuarantineDone>;
/// <summary>"Purge now": deletes this app's quarantined chats for good. <paramref name="Confirm"/> is the word PURGE.</summary>
[Bridge("storage.quarantine.purge", Write = true)] public sealed record QuarantinePurgeRequest(string Confirm) : IJobRequest<QuarantineDone>;

/// <summary>PurgeAfter: ISO 8601, "" when unknown.</summary>
public sealed record QuarantineRow(string Id, string Title, long Bytes, string PurgeAfter, bool Partial, bool Elsewhere, string Folder);
public sealed record QuarantineView(IReadOnlyList<QuarantineRow> Rows, long Bytes);
public sealed record QuarantineDone(string Message);

public static partial class StorageWriteEndpoints
{
    private static void RegisterQuarantine(Dispatcher calls, Func<StorageWriteContext> context)
    {
        calls.Handle<QuarantineListRequest, QuarantineView>(_ => Run(() => ListQuarantine(Store(context()))));
        calls.Handle<QuarantineRestoreRequest, QuarantineDone>(r => Run(() => RestoreQuarantined(context(), r.Id)));
        calls.HandleJob<QuarantinePurgeRequest, QuarantineDone>((r, _, cancel) => Run(() =>
        {
            var done = Store(context()).PurgeNow(r.Confirm, cancel);
            return new QuarantineDone(Purged(done));
        }));
    }

    private static QuarantineStore Store(StorageWriteContext c) =>
        c.Machine().Quarantine ?? throw new StorageException("The quarantine is not available here.");

    private static string Purged(PurgeOutcome done) =>
        $"{done.Purged} item{(done.Purged == 1 ? "" : "s")} deleted for good." +
        (done.Partial > 0 ? $" {done.Partial} could only be deleted in part; the rest is tried again later." : "");

    private static QuarantineView ListQuarantine(QuarantineStore store)
    {
        var rows = store.Groups().Select(g => new QuarantineRow(g.Id, g.Label, g.Bytes,
            g.PurgeAfter?.ToString("o", System.Globalization.CultureInfo.InvariantCulture) ?? "", g.Partial, g.Elsewhere,
            Path.GetDirectoryName(g.Paths[0]) ?? "")).ToList();
        return new(rows, rows.Where(r => !r.Elsewhere).Sum(r => r.Bytes));
    }

    // only into the folders chats are read from, and never under an app that is running
    private static QuarantineDone RestoreQuarantined(StorageWriteContext c, string id)
    {
        var roots = c.Roots();
        var running = c.Running();
        var folders = roots.ClaudeProfiles.Select(p => (p.SessionRoot, p.Name, Open: running.Of("claude").Contains(p.Id, StringComparer.OrdinalIgnoreCase)))
            .Concat(roots.AgyDirs.Select(d => (d.Home, d.Name, Open: running.Of("antigravity").Contains(d.Id, StringComparer.OrdinalIgnoreCase))))
            .ToList();
        Store(c).Restore(id, path =>
        {
            // held by a version that still read Gemini CLI: it can be purged, never put back
            if (path.Contains(@"\.gemini\tmp\", StringComparison.OrdinalIgnoreCase)) return "Gemini CLI is no longer supported";
            if (!StorageGuard.PathAllowed(path, [roots.ClaudeProjects, .. folders.Select(f => f.Item1)])) return $"{path} is not inside a known chat folder";
            try { AgyPaths.CheckIsolated(path); }
            catch (AgyException ex) { return ex.Message; }
            var open = folders.FirstOrDefault(f => f.Open && StorageGuard.PathAllowed(path, [f.Item1]));
            return open.Item1 is null ? null : $"close {open.Name} first: its app is running";
        });
        return new("Restored. Scan again to list it.");
    }
}
