using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>A threads row of state_5.sqlite, as it is kept in the scan cache.</summary>
public sealed record StorageCodexRow(string Id, string? Cwd, string? Title, string? Name, long Archived, double? Created, double? Updated,
    long? UpdatedMs, string? Source);

/// <summary>
/// One session per Codex thread: the rollout (.jsonl or .jsonl.zst, under sessions or archived_sessions) and the threads row.
/// Rows without a file and files without a row are both listed.
/// </summary>
public static partial class StorageInventory
{
    private static IEnumerable<StorageSession> Codex(IReadOnlyList<StorageHome> homes, Scan scan, IReadOnlySet<string>? only = null)
    {
        var sessions = new List<StorageSession>();
        foreach (var home in homes)
        {
            if (scan.Ct.IsCancellationRequested || !Directory.Exists(home.Home)) continue;
            var files = Rollouts(home.Home, scan.Ct);
            var database = Path.Combine(home.Home, "state_5.sqlite");
            var rows = Rows(database, scan, $"Codex database of profile '{home.Name}' could not be read", CodexRows, out var unreadable);
            var byId = new Dictionary<string, StorageCodexRow>(Same);
            foreach (var row in rows) byId[row.Id] = row;
            var ids = byId.Keys.Concat(files.Keys.Where(k => !byId.ContainsKey(k))).Where(id => only is null || only.Contains(id)).ToList();
            scan.Expect("codex", ids.Count);

            foreach (var id in ids)
            {
                if (scan.Ct.IsCancellationRequested) break;
                var b = new Builder("codex", id, home.Id) { Flags = new StorageFlags(DbUnreadable: unreadable), Source = CodexChats.SourceName(null) };
                b.Profile(home.Id, home.Name);
                var rollouts = files.GetValueOrDefault(id) ?? [];
                foreach (var file in rollouts)
                    b.Parts.Add(new StoragePart("rollout", file.FullName, "file", file.Length, file.LastWriteTimeUtc.Ticks));
                var zst = rollouts.Any(f => f.Name.EndsWith(".zst", StringComparison.OrdinalIgnoreCase));
                b.Flags = b.Flags with { HasZst = zst, Trimmable = rollouts.Count > 0 && !zst };
                if (byId.TryGetValue(id, out var row))
                {
                    b.Parts.Add(new StoragePart("threads-row", database, "row", Files: 0));
                    b.Source = CodexChats.SourceName(row.Source);
                    b.AltTitle = NotEmpty(row.Name) ?? NotEmpty(row.Title);
                    b.Cwd = NotEmpty(row.Cwd);
                    b.Activity = row.UpdatedMs ?? (long)((row.Updated ?? 0) * 1000);
                    if (row.Created > 0) b.Created = (long)(row.Created.Value * 1000);
                    b.Flags = b.Flags with { CodexArchived = row.Archived != 0, Subagent = (row.Source ?? "").Contains("subagent") };
                }
                else b.Flags = b.Flags with { NoRow = true };
                b.ActivityFromParts();
                sessions.Add(b.Build());
                scan.Step("codex");
            }
        }
        return sessions;
    }

    // the rollout files of a Codex home by thread id
    private static Dictionary<string, List<FileInfo>> Rollouts(string home, CancellationToken ct)
    {
        var files = new Dictionary<string, List<FileInfo>>(Same);
        foreach (var sub in new[] { "sessions", "archived_sessions" })
            foreach (var file in DirMeasure.Files(Path.Combine(home, sub), ct))
                if (Regex.Match(file.Name, $@"-({GuidPattern})\.jsonl(\.zst)?\z", RegexOptions.IgnoreCase) is { Success: true } m)
                {
                    if (!files.TryGetValue(m.Groups[1].Value, out var list)) files[m.Groups[1].Value] = list = [];
                    list.Add(file);
                }
        return files;
    }

    private static string? NotEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    // the rows of a database, cached by the size and time of the file and its -wal together, because the app writes the -wal first
    private static List<T> Rows<T>(string database, Scan scan, string failure, Func<SqliteReader, List<T>> query, out bool unreadable)
    {
        unreadable = false;
        if (!File.Exists(database)) return [];
        try
        {
            long size = 0, ticks = 0;
            foreach (var file in new[] { new FileInfo(database), new FileInfo(database + "-wal") }.Where(f => f.Exists))
            {
                size += file.Length;
                ticks = Math.Max(ticks, file.LastWriteTimeUtc.Ticks);
            }
            return scan.Cache.Get(database, size, ticks, path =>
            {
                var snapshot = SqliteReader.Snapshot(path, null);
                try
                {
                    using var reader = new SqliteReader(snapshot);
                    return query(reader);
                }
                finally { SqliteReader.Remove(snapshot); }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            unreadable = true;
            scan.Warnings.Add($"{failure}: {ex.Message}");
            return [];
        }
    }

    private static List<StorageCodexRow> CodexRows(SqliteReader reader) => reader
        .Query("select id, cwd, title, name, archived, created_at, updated_at, updated_at_ms, source from threads")
        .Select(r => new StorageCodexRow(Text(r, "id") ?? "", CodexChats.FromCodexPath(Text(r, "cwd")), Text(r, "title"), Text(r, "name"),
            (long)(Number(r, "archived") ?? 0), Number(r, "created_at"), Number(r, "updated_at"), (long?)Number(r, "updated_at_ms"), Text(r, "source")))
        .ToList();

    private static string? Text(Dictionary<string, object?> row, string name) => row.GetValueOrDefault(name)?.ToString();

    private static double? Number(Dictionary<string, object?> row, string name) => row.GetValueOrDefault(name) switch
    {
        long n => n,
        double d => d,
        _ => null,
    };
}
