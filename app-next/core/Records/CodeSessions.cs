namespace Switcher.Core;

public sealed record CodeSession(string File, string Account, string Org, string Title, string Folder, DateTime UpdatedUtc,
    string Id, string? Parent, string? SpawnedFrom, double Activity);

/// <summary>The chat records of one profile (Get-CodeSessions): root\account\org\local_*.json.</summary>
public static class CodeSessions
{
    private static readonly string[] TitleNames = ["title", "name", "summary", "customTitle", "displayName"];
    private static readonly string[] FolderNames = ["cwd", "workingDirectory", "projectPath", "folder", "path"];

    /// <summary>The same chat under two accounts is listed once, from the file written last; newest file first.</summary>
    public static List<CodeSession> List(string root, CancellationToken ct = default)
    {
        var found = new Dictionary<string, CodeSession>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root)) return [];
        foreach (var account in new DirectoryInfo(root).GetDirectories())
        {
            foreach (var org in account.GetDirectories())
            {
                FileInfo[] files;
                // broken junctions left by Claude's data move must not abort the list
                try { files = org.GetFiles("local_*.json"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = Read(file, account.Name, org.Name);
                    if (!found.TryGetValue(file.Name, out var other) || other.UpdatedUtc < entry.UpdatedUtc) found[file.Name] = entry;
                }
            }
        }
        return [.. found.Values.OrderByDescending(s => s.UpdatedUtc)];
    }

    private static CodeSession Read(FileInfo file, string account, string org)
    {
        var head = ChatHead.Read(file.FullName);
        var id = Path.GetFileNameWithoutExtension(file.Name);
        var folder = head?.FirstValue(FolderNames);
        var title = head?.FirstValue(TitleNames) ?? $"Chat {(id.Length > 6 ? id.Substring(6, Math.Min(8, id.Length - 6)) : id)}";
        var leaf = folder is null ? ""
            : folder.Contains("\\scratch-workspaces\\", StringComparison.OrdinalIgnoreCase) ? "(no folder)"
            : Path.GetFileName(folder.TrimEnd('\\', '/'));
        var spawned = head?.SpawnedFrom?.FirstValue("sessionId");
        return new CodeSession(file.FullName, account, org, title, leaf, file.LastWriteTimeUtc, id, head?.FirstValue("forkedFromSessionId"),
            spawned, ChatHead.Activity(head, file.LastWriteTimeUtc));
    }
}
