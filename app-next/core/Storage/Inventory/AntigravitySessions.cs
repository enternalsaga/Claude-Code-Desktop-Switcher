using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>A row of conversation_summaries, as it is kept in the scan cache.</summary>
public sealed record StorageAgyRow(string Id, string? Title, string? Preview, string? Modified, string? Uris);

/// <summary>
/// Storage.Inventory.Antigravity.ps1: one session per conversation file (.db or .pb with its -wal and -shm), plus its brain
/// folder and its summaries row.
/// </summary>
public static partial class StorageInventory
{
    private static IEnumerable<StorageSession> Antigravity(IReadOnlyList<StorageHome> folders, Scan scan)
    {
        var sessions = new List<StorageSession>();
        foreach (var folder in folders)
        {
            var conversations = Path.Combine(folder.Home, "conversations");
            if (scan.Ct.IsCancellationRequested || folder.Home.Length == 0 || !Directory.Exists(conversations)) continue;
            var byId = new Dictionary<string, List<(FileInfo File, string Role)>>(Same);
            foreach (var file in DirMeasure.Entries(conversations).OfType<FileInfo>())
            {
                var m = Regex.Match(file.Name, @"\A(.+?)\.(db|pb)(-wal|-shm)?\z", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                if (!byId.TryGetValue(m.Groups[1].Value, out var list)) byId[m.Groups[1].Value] = list = [];
                var role = Same.Equals(m.Groups[2].Value, "pb") ? "conversation-pb"
                    : m.Groups[3].Value.ToLowerInvariant() switch { "-wal" => "conversation-wal", "-shm" => "conversation-shm", _ => "conversation-db" };
                list.Add((file, role));
            }
            var database = Path.Combine(folder.Home, "conversation_summaries.db");
            var rows = new Dictionary<string, StorageAgyRow>(Same);
            var read = Rows(database, scan, $"Antigravity summaries of '{folder.Name}' could not be read", AgyRows, out var unreadable);
            foreach (var row in read) rows[row.Id] = row;
            scan.Expect("antigravity", byId.Count);

            foreach (var (id, files) in byId)
            {
                if (scan.Ct.IsCancellationRequested) break;
                var b = new Builder("antigravity", id, folder.Id) { Flags = new StorageFlags(DbUnreadable: unreadable) };
                b.Profile(folder.Id, folder.Name);
                foreach (var (file, role) in files)
                    b.Parts.Add(new StoragePart(role, file.FullName, "file", file.Length, file.LastWriteTimeUtc.Ticks));
                var brain = Path.Combine(folder.Home, "brain", id);
                if (Directory.Exists(brain))
                {
                    var size = DirMeasure.Measure(brain, scan.Ct);
                    b.Parts.Add(new StoragePart("brain", brain, "dir", size.Bytes, size.NewestTicks, Files: size.Files));
                }
                if (rows.TryGetValue(id, out var row))
                {
                    b.Parts.Add(new StoragePart("summary-row", database, "row", Files: 0));
                    b.AltTitle = NotEmpty(row.Title) ?? NotEmpty(row.Preview);
                    b.Cwd = Workspace(row.Uris);
                    if (StorageMetaReader.Milliseconds(row.Modified) is { } at && at != 0) b.Activity = at;
                }
                b.ActivityFromParts();
                sessions.Add(b.Build());
                scan.Step("antigravity");
            }
        }
        return sessions;
    }

    private static List<StorageAgyRow> AgyRows(SqliteReader reader) => reader
        .Query("select conversation_id, title, preview, last_modified_time, workspace_uris from conversation_summaries")
        .Select(r => new StorageAgyRow(Text(r, "conversation_id") ?? "", Text(r, "title"), Text(r, "preview"), Text(r, "last_modified_time"),
            Text(r, "workspace_uris")))
        .ToList();

    // the first file:/// workspace of a summaries row as a Windows path
    private static string? Workspace(string? uris)
    {
        var m = Regex.Match(uris ?? "", @"file:///([^\s"",\]]+)", RegexOptions.IgnoreCase);
        return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value).Replace('/', '\\') : null;
    }
}
