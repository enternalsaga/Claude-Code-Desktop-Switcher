using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>A row of conversation_summaries, as it is kept in the scan cache.</summary>
public sealed record StorageAgyRow(string Id, string? Title, string? Preview, string? Modified, string? Uris, string? Parent = null,
    string? AgentName = null);

/// <summary>
/// Storage.Inventory.Antigravity.ps1: one session per conversation file (.db or .pb with its -wal and -shm), plus its brain
/// folder and its summaries row.
/// </summary>
public static partial class StorageInventory
{
    private static IEnumerable<StorageSession> Antigravity(IReadOnlyList<StorageHome> folders, Scan scan, IReadOnlySet<string>? only = null)
    {
        var sessions = new List<StorageSession>();
        foreach (var folder in folders)
        {
            var conversations = Path.Combine(folder.Home, "conversations");
            if (scan.Ct.IsCancellationRequested || folder.Home.Length == 0 || !Directory.Exists(conversations)) continue;
            var byId = Conversations(folder.Home);
            var database = Path.Combine(folder.Home, "conversation_summaries.db");
            var rows = new Dictionary<string, StorageAgyRow>(Same);
            var read = Rows(database, scan, $"Antigravity summaries of '{folder.Name}' could not be read", AgyRows, out var unreadable);
            foreach (var row in read) rows[row.Id] = row;
            var picked = byId.Where(c => only is null || only.Contains(c.Key)).ToList();
            scan.Expect("antigravity", picked.Count);

            foreach (var (id, files) in picked)
            {
                if (scan.Ct.IsCancellationRequested) break;
                var b = new Builder("antigravity", id, folder.Id) { Flags = new StorageFlags(DbUnreadable: unreadable), Source = folder.Kind switch { "ide" => "IDE", "cli" => "CLI", _ => "App" } };
                b.Profile(folder.Id, folder.Name);
                foreach (var (file, role) in files)
                    b.Parts.Add(new StoragePart(role, file.FullName, "file", file.Length, file.LastWriteTimeUtc.Ticks));
                var brain = Path.Combine(folder.Home, "brain", id);
                if (Directory.Exists(brain))
                {
                    var size = DirMeasure.Measure(brain, scan.Ct);
                    b.Parts.Add(new StoragePart("brain", brain, "dir", size.Bytes, size.NewestTicks, Files: size.Files));
                }
                var row = rows.GetValueOrDefault(id);
                b.AltTitle = AgyTitles.Of(folder.Home, id, row?.Title, row?.Preview, row?.Parent, row?.AgentName);
                if (row is not null)
                {
                    b.Parts.Add(new StoragePart("summary-row", database, "row", Files: 0));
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

    // the conversation files of an Antigravity data folder by conversation id
    private static Dictionary<string, List<(FileInfo File, string Role)>> Conversations(string home, Func<string, IReadOnlyList<FileSystemInfo>>? entries = null)
    {
        var byId = new Dictionary<string, List<(FileInfo File, string Role)>>(Same);
        foreach (var file in (entries ?? DirMeasure.Entries)(Path.Combine(home, "conversations")).OfType<FileInfo>())
        {
            var m = Regex.Match(file.Name, @"\A(.+?)\.(db|pb)(-wal|-shm)?\z", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            if (!byId.TryGetValue(m.Groups[1].Value, out var list)) byId[m.Groups[1].Value] = list = [];
            var role = Same.Equals(m.Groups[2].Value, "pb") ? "conversation-pb"
                : m.Groups[3].Value.ToLowerInvariant() switch { "-wal" => "conversation-wal", "-shm" => "conversation-shm", _ => "conversation-db" };
            list.Add((file, role));
        }
        return byId;
    }

    private static List<StorageAgyRow> AgyRows(SqliteReader reader)
    {
        var columns = AgyTitles.Columns(reader, "conversation_id", "title", "preview", "last_modified_time", "workspace_uris",
            "parent_conversation_id", "agent_name");
        return reader.Query($"select {columns} from conversation_summaries")
            .Select(r => new StorageAgyRow(Text(r, "conversation_id") ?? "", Text(r, "title"), Text(r, "preview"), Text(r, "last_modified_time"),
                Text(r, "workspace_uris"), Text(r, "parent_conversation_id"), Text(r, "agent_name")))
            .ToList();
    }

    // the first file:/// workspace of a summaries row as a Windows path
    private static string? Workspace(string? uris)
    {
        var m = Regex.Match(uris ?? "", @"file:///([^\s"",\]]+)", RegexOptions.IgnoreCase);
        return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value).Replace('/', '\\') : null;
    }
}
