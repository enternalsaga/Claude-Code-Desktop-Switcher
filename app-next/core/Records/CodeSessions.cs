using System.Collections.Concurrent;

namespace Switcher.Core;

public sealed record CodeSession(string File, string Account, string Org, string Title, string Folder, DateTime UpdatedUtc,
    string Id, string? Parent, string? SpawnedFrom, double Activity, string? Cwd = null, string? Cli = null, string? DisplayParent = null,
    bool OldLink = false, bool Archived = false);

/// <summary>The chat records of one profile (Get-CodeSessions): root\account\org\local_*.json.</summary>
public static class CodeSessions
{
    private static readonly string[] TitleNames = ["title", "name", "summary", "customTitle", "displayName"];
    private static readonly string[] FolderNames = ["cwd", "workingDirectory", "projectPath", "folder", "path"];
    // the working folder the tree and the project filter group by (the claude ListChats adapter)
    private static readonly string[] CwdNames = ["cwd", "originCwd", "workingDirectory"];

    /// <summary>
    /// The same chat under two accounts is listed once, from the file written last; newest file first. A record is large, so
    /// they are read eight at a time; <paramref name="progress"/> gets (done, total) every 50.
    /// </summary>
    public static List<CodeSession> List(string root, CancellationToken ct = default, Action<int, int>? progress = null)
    {
        if (!Directory.Exists(root)) return [];
        var files = new List<(FileInfo File, string Account, string Org)>();
        foreach (var account in Folders(new DirectoryInfo(root)))
        {
            foreach (var org in Folders(account))
            {
                // broken junctions left by Claude's data move must not abort the list
                try { foreach (var file in org.GetFiles("local_*.json")) files.Add((file, account.Name, org.Name)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        var read = new ConcurrentBag<CodeSession>();
        var done = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, f =>
        {
            // a record deleted since the folder was listed is left out
            if (f.File.Exists)
                read.Add(Entry(f.File.FullName, Path.GetFileNameWithoutExtension(f.File.Name), ChatHead.Read(f.File.FullName),
                    f.File.LastWriteTimeUtc, f.Account, f.Org));
            var n = Interlocked.Increment(ref done);
            if (n % 50 == 0 || n == files.Count) progress?.Invoke(n, files.Count);
        });

        return read.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(s => s.UpdatedUtc).ThenBy(s => s.File, StringComparer.OrdinalIgnoreCase).First())
            .OrderByDescending(s => s.UpdatedUtc).ThenBy(s => s.File, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static DirectoryInfo[] Folders(DirectoryInfo folder)
    {
        try { return folder.GetDirectories(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    internal static CodeSession Entry(string path, string id, ChatHead? head, DateTime writtenUtc, string account, string org)
    {
        var folder = head?.FirstValue(FolderNames);
        var title = head?.FirstValue(TitleNames) ?? $"Chat {(id.Length > 6 ? id.Substring(6, Math.Min(8, id.Length - 6)) : id)}";
        var leaf = folder is null ? ""
            : folder.Contains("\\scratch-workspaces\\", StringComparison.OrdinalIgnoreCase) ? "(no folder)"
            : Path.GetFileName(folder.TrimEnd('\\', '/'));
        // a chat moved to the top level keeps both links; Claude Desktop follows neither then
        var detached = head?.Values.GetValueOrDefault("lineageDetached") is true;
        var forked = detached ? null : head?.FirstValue("forkedFromSessionId");
        var spawned = detached ? null : head?.SpawnedFrom?.FirstValue("sessionId");
        return new CodeSession(path, account, org, title, leaf, writtenUtc, id, forked,
            spawned, ChatHead.Activity(head, writtenUtc), head?.FirstValue(CwdNames),
            head?.FirstValue("cliSessionId"), head?.FirstValue("displayParentSessionId"), HiddenChats.OldLink(head),
            head?.Values.GetValueOrDefault("isArchived") is true);
    }
}
